using System.Globalization;
using System.Text.Json;
using KoopTakip;
using Microsoft.Data.Sqlite;

// ContentRootPath'i çalıştırılabilir dosyanın kendi konumuna sabitliyoruz: Windows servisi olarak
// başlatıldığında SCM'in verdiği çalışma dizini (System32) yüzünden veritabanının yanlış konumda
// (ve boş olarak) oluşturulmasını önler; hem servis hem elle çalıştırma için tutarlı davranır.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Host.UseWindowsService();
builder.Services.AddHostedService<ReminderService>();
builder.Services.AddHostedService<BackupService>();
builder.Services.AddHostedService<ScheduledBulkDebtService>();

var app = builder.Build();

// ---- Başlangıç ----
Auth.SetSecret(app.Configuration["Jwt:Secret"] ?? "default-secret-change-me");
Db.Init(Path.Combine(app.Environment.ContentRootPath, "koop.db"));
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
Receipts.Init(Path.Combine(app.Environment.ContentRootPath, "wwwroot"));
Pdf.Init(Path.Combine(app.Environment.ContentRootPath, "wwwroot"));

app.UseDefaultFiles();
// index.html/app.js/style.css sık güncellendiği için tarayıcı önbelleğinde eski sürümde takılı
// kalabiliyor (kullanıcı yeni bir özelliği görememesi/eski davranışın çalışması şeklinde ortaya
// çıkıyor); bu küçük, düşük-trafikli admin aracında performans kaygısı önemsiz olduğundan statik
// dosyalar için önbelleklemeyi tamamen kapatıyoruz ki her deploy sonrası otomatik güncel gelsinler.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        ctx.Context.Response.Headers.Pragma = "no-cache";
        ctx.Context.Response.Headers.Expires = "0";
    }
});

Auth.Principal? Who(HttpContext ctx) => Auth.Validate(ctx.Request.Headers["Authorization"]);
bool ValidDate(string s) => DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

string FormatTrDate(string ymd) { var p = ymd.Split('-'); return $"{p[2]}.{p[1]}.{p[0]}"; }

// Verilen tarih aralığının (varsa kendisi hariç) mevcut faiz tanımlarıyla çakışıp çakışmadığını kontrol eder;
// çakışma varsa hangi tanımla çakıştığını da döner (kullanıcıya net bir mesaj gösterebilmek için).
(string Start, string End)? FindRateOverlap(SqliteConnection con, string start, string end, long? excludeId)
{
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT start_date,end_date FROM params WHERE start_date<=$end AND end_date>=$start" +
                       (excludeId.HasValue ? " AND id<>$id" : "") + " LIMIT 1";
    cmd.Parameters.AddWithValue("$start", start);
    cmd.Parameters.AddWithValue("$end", end);
    if (excludeId.HasValue) cmd.Parameters.AddWithValue("$id", excludeId.Value);
    using var r = cmd.ExecuteReader();
    if (r.Read()) return (r.GetString(0), r.GetString(1));
    return null;
}

// Yapay Zeka asistanının döndürdüğü esnek satır verisini (JsonElement) Excel/PDF üretimi için
// düz .NET tiplerine (double/bool/string) çevirir.
(List<string> Columns, List<Dictionary<string, object?>> Rows) NormalizeReportRows(
    List<string>? columns, List<Dictionary<string, JsonElement>>? rawRows)
{
    var cols = columns ?? new List<string>();
    var rows = new List<Dictionary<string, object?>>();
    if (rawRows != null)
    {
        foreach (var rr in rawRows)
        {
            var d = new Dictionary<string, object?>();
            foreach (var kv in rr)
                d[kv.Key] = kv.Value.ValueKind switch
                {
                    JsonValueKind.Number => kv.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => kv.Value.ToString()
                };
            rows.Add(d);
        }
    }
    return (cols, rows);
}

// ============ GİRİŞ ============
app.MapPost("/api/login", (LoginReq req) =>
{
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,kod,name,username,pass_hash,pass_salt,email,is_admin,phone,address FROM users WHERE username=$u";
    cmd.Parameters.AddWithValue("$u", req.Username ?? "");
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.Json(new { error = "Kullanıcı adı veya şifre hatalı." }, statusCode: 401);
    if (!Auth.VerifyPassword(req.Password ?? "", r.GetString(4), r.GetString(5)))
        return Results.Json(new { error = "Kullanıcı adı veya şifre hatalı." }, statusCode: 401);

    long id = r.GetInt64(0);
    bool admin = r.GetInt64(7) == 1;
    var token = Auth.CreateToken(id, admin);
    return Results.Ok(new
    {
        token,
        user = new
        {
            id,
            kod = r.IsDBNull(1) ? "" : r.GetString(1),
            name = r.GetString(2),
            username = r.GetString(3),
            email = r.IsDBNull(6) ? "" : r.GetString(6),
            isAdmin = admin,
            phone = r.IsDBNull(8) ? "" : r.GetString(8),
            address = r.IsDBNull(9) ? "" : r.GetString(9)
        }
    });
});

// ============ ÜYE (kendi verisi) ============
app.MapGet("/api/me", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,kod,name,username,email,is_admin,phone,address FROM users WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", p.UserId);
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.Unauthorized();
    return Results.Ok(new
    {
        id = r.GetInt64(0),
        kod = r.IsDBNull(1) ? "" : r.GetString(1),
        name = r.GetString(2),
        username = r.GetString(3),
        email = r.IsDBNull(4) ? "" : r.GetString(4),
        isAdmin = r.GetInt64(5) == 1,
        phone = r.IsDBNull(6) ? "" : r.GetString(6),
        address = r.IsDBNull(7) ? "" : r.GetString(7)
    });
});

// -- Üye kendi iletişim bilgilerini (e-posta/telefon/adres) günceller; değişiklik admin için loglanır --
app.MapPut("/api/me/contact", (HttpContext ctx, MeContactReq req) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();

    string kod, name, oldEmail, oldPhone, oldAddress;
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT kod,name,email,phone,address FROM users WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", p.UserId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return Results.Unauthorized();
        kod = r.IsDBNull(0) ? "" : r.GetString(0);
        name = r.GetString(1);
        oldEmail = r.IsDBNull(2) ? "" : r.GetString(2);
        oldPhone = r.IsDBNull(3) ? "" : r.GetString(3);
        oldAddress = r.IsDBNull(4) ? "" : r.GetString(4);
    }

    string newEmail = (req.Email ?? "").Trim();
    string newPhone = (req.Phone ?? "").Trim();
    string newAddress = (req.Address ?? "").Trim();

    if (newEmail == oldEmail && newPhone == oldPhone && newAddress == oldAddress)
        return Results.Ok(new { ok = true, changed = false });

    using (var log = con.CreateCommand())
    {
        log.CommandText = @"INSERT INTO contact_change_log(user_id,kod,name,old_email,old_phone,old_address,new_email,new_phone,new_address,changed_at)
                             VALUES($u,$k,$n,$oe,$op,$oa,$ne,$np,$na,$c)";
        log.Parameters.AddWithValue("$u", p.UserId);
        log.Parameters.AddWithValue("$k", kod);
        log.Parameters.AddWithValue("$n", name);
        log.Parameters.AddWithValue("$oe", oldEmail);
        log.Parameters.AddWithValue("$op", oldPhone);
        log.Parameters.AddWithValue("$oa", oldAddress);
        log.Parameters.AddWithValue("$ne", newEmail);
        log.Parameters.AddWithValue("$np", newPhone);
        log.Parameters.AddWithValue("$na", newAddress);
        log.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        log.ExecuteNonQuery();
    }
    using (var upd = con.CreateCommand())
    {
        upd.CommandText = "UPDATE users SET email=$e,phone=$ph,address=$a WHERE id=$id";
        upd.Parameters.AddWithValue("$e", newEmail);
        upd.Parameters.AddWithValue("$ph", newPhone);
        upd.Parameters.AddWithValue("$a", newAddress);
        upd.Parameters.AddWithValue("$id", p.UserId);
        upd.ExecuteNonQuery();
    }
    return Results.Ok(new { ok = true, changed = true });
});

app.MapGet("/api/me/ledger", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    var L = Ledger.ForUser(con, p.UserId, Ledger.LoadPeriods(con));
    return Results.Ok(new { rows = L.Rows, totals = new { borc = L.TBorc, odeme = L.TOdeme, faiz = L.TFaiz, bakiye = L.Bal } });
});

// -- Üyenin kendi hareket dökümünü, kayıtlı e-posta adresine gönderir (SMTP ayarları Parametreler'den) --
app.MapPost("/api/me/ledger/email", async (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();

    string name = "", email = "", kod = "";
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT name,email,kod FROM users WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", p.UserId);
        using var r = cmd.ExecuteReader();
        if (r.Read()) { name = r.GetString(0); email = r.IsDBNull(1) ? "" : r.GetString(1); kod = r.IsDBNull(2) ? "" : r.GetString(2); }
    }
    if (string.IsNullOrWhiteSpace(email))
        return Results.BadRequest(new { error = "E-posta gönderebilmek için önce İletişim Bilgilerim bölümünden e-posta adresinizi girip kaydetmeniz gerekiyor." });

    var (cfg, _, _) = Program.ReadMailSettings(con);
    if (!Mailer.Configured(cfg))
        return Results.BadRequest(new { error = "Sistem SMTP ayarları yapılmamış. Lütfen yönetici ile iletişime geçin." });

    var L = Ledger.ForUser(con, p.UserId, Ledger.LoadPeriods(con));
    string money(double n) => n.ToString("#,##0.00", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) + " ₺";
    string trDate(string ymd) { var parts = ymd.Split('-'); return parts.Length == 3 ? $"{parts[2]}.{parts[1]}.{parts[0]}" : ymd; }
    string kindLabel(string k) => k == "borc" ? "Borç" : k == "odeme" ? "Ödeme" : "Faiz";

    var rowsHtml = new System.Text.StringBuilder();
    foreach (var row in L.Rows)
    {
        rowsHtml.Append($@"<tr>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec;font-family:monospace'>{trDate(row.Date)}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec'>{System.Net.WebUtility.HtmlEncode(kindLabel(row.Kind))}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec'>{System.Net.WebUtility.HtmlEncode(row.Type)}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec'>{System.Net.WebUtility.HtmlEncode(row.Desc)}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec;text-align:right'>{(row.Borc > 0 ? money(row.Borc) : "—")}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec;text-align:right'>{(row.Odeme > 0 ? money(row.Odeme) : "—")}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec;text-align:right'>{(row.Faiz > 0 ? money(row.Faiz) : "—")}</td>
            <td style='padding:8px 10px;border-bottom:1px solid #e6e8ec;text-align:right;font-weight:600'>{money(row.Bal)}</td>
        </tr>");
    }

    string bodyHtml = $@"<div style='font-family:Arial,sans-serif;color:#222;max-width:760px'>
        <p>Sayın <b>{System.Net.WebUtility.HtmlEncode(name)}</b>,</p>
        <p>{(string.IsNullOrEmpty(kod) ? "" : $"Üye Kodu: <b>{System.Net.WebUtility.HtmlEncode(kod)}</b><br>")}Talebiniz üzerine hesap hareket dökümünüz aşağıdadır.</p>
        <table style='border-collapse:collapse;width:100%;font-size:13px;margin-top:10px'>
            <thead><tr style='background:#f3f5f9'>
                <th style='padding:8px 10px;text-align:left'>Tarih</th><th style='padding:8px 10px;text-align:left'>İşlem</th>
                <th style='padding:8px 10px;text-align:left'>Tip</th><th style='padding:8px 10px;text-align:left'>Açıklama</th>
                <th style='padding:8px 10px;text-align:right'>Borç</th><th style='padding:8px 10px;text-align:right'>Ödeme</th>
                <th style='padding:8px 10px;text-align:right'>Faiz</th><th style='padding:8px 10px;text-align:right'>Bakiye</th>
            </tr></thead>
            <tbody>{rowsHtml}</tbody>
            <tfoot><tr style='background:#f3f5f9;font-weight:700'>
                <td colspan='4' style='padding:8px 10px'>TOPLAM</td>
                <td style='padding:8px 10px;text-align:right'>{money(L.TBorc)}</td>
                <td style='padding:8px 10px;text-align:right'>{money(L.TOdeme)}</td>
                <td style='padding:8px 10px;text-align:right'>{money(L.TFaiz)}</td>
                <td style='padding:8px 10px;text-align:right'>{money(L.Bal)}</td>
            </tr></tfoot>
        </table>
        <p style='color:#888;font-size:12px;margin-top:20px'>Bu e-posta Kooperatif Aidat Takip Sistemi üzerinden, üyenin kendi talebiyle otomatik gönderilmiştir.</p>
    </div>";

    var sendErr = await Mailer.SendPlain(cfg, email, $"Hesap Hareket Dökümü — {name}", bodyHtml);
    if (sendErr != null) return Results.BadRequest(new { error = sendErr });
    return Results.Ok(new { ok = true, email });
});

app.MapGet("/api/me/export", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    var bytes = Excel.MemberLedger(con, p.UserId, Ledger.LoadPeriods(con));
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "aidat-defterim.xlsx");
});

// ============ ADMIN ============
IResult? RequireAdmin(HttpContext ctx, out Auth.Principal p)
{
    p = null!;
    var pr = Who(ctx);
    if (pr == null) return Results.Unauthorized();
    if (!pr.IsAdmin) return Results.Json(new { error = "Yetkisiz." }, statusCode: 403);
    p = pr; return null;
}

// -- Dashboard: tüm üyelerin toplulaştırılmış özeti --
app.MapGet("/api/dashboard", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var periods = Ledger.LoadPeriods(con);

    var memberIds = new List<long>();
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT id FROM users WHERE is_admin=0";
        using var r = cmd.ExecuteReader();
        while (r.Read()) memberIds.Add(r.GetInt64(0));
    }

    double tBorc = 0, tOdeme = 0, tFaiz = 0, tBal = 0;
    foreach (var uid in memberIds)
    {
        var L = Ledger.ForUser(con, uid, periods);
        tBorc += L.TBorc; tOdeme += L.TOdeme; tFaiz += L.TFaiz; tBal += L.Bal;
    }

    double monthlyPayment;
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT COALESCE(SUM(amount),0) FROM transactions WHERE kind='odeme' AND date LIKE $m";
        cmd.Parameters.AddWithValue("$m", DateTime.Now.ToString("yyyy-MM") + "-%");
        monthlyPayment = Convert.ToDouble(cmd.ExecuteScalar());
    }

    string? lastPaymentDate = Db.Scalar(con, "SELECT MAX(date) FROM transactions WHERE kind='odeme'") as string;
    string? lastBulkDebtDate = Db.Scalar(con, "SELECT MAX(date) FROM transactions WHERE kind='borc' AND source='bulk'") as string;

    return Results.Ok(new
    {
        memberCount = memberIds.Count,
        totalDebt = tBorc,
        totalPayment = tOdeme,
        remainingDebt = tBorc - tOdeme,
        monthlyPayment,
        totalInterest = tFaiz,
        remainingBalance = tBal,
        lastPaymentDate,
        lastBulkDebtDate
    });
});

// -- Genel Bakış: başlangıçtan bugüne aylık kümülatif toplam borç / ödeme / (faiz dahil) kalan borç (çizgi grafik için) --
app.MapGet("/api/dashboard/trend", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var periods = Ledger.LoadPeriods(con);

    var memberIds = new List<long>();
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT id FROM users WHERE is_admin=0";
        using var r = cmd.ExecuteReader();
        while (r.Read()) memberIds.Add(r.GetInt64(0));
    }

    // Her üye için: "yyyy-MM" -> o ay sonu itibarıyla kümülatif (borç, ödeme, faiz dahil bakiye)
    string? globalMinMonth = null;
    var perMember = new List<Dictionary<string, (double borc, double odeme, double bal)>>();
    foreach (var uid in memberIds)
    {
        var L = Ledger.ForUser(con, uid, periods);
        if (L.Rows.Count == 0) continue;
        var monthly = new Dictionary<string, (double borc, double odeme, double bal)>();
        double runBorc = 0, runOdeme = 0;
        foreach (var row in L.Rows)
        {
            runBorc += row.Borc; runOdeme += row.Odeme;
            monthly[row.Date.Substring(0, 7)] = (runBorc, runOdeme, row.Bal);
        }
        perMember.Add(monthly);
        var firstMonth = L.Rows[0].Date.Substring(0, 7);
        if (globalMinMonth == null || string.CompareOrdinal(firstMonth, globalMinMonth) < 0) globalMinMonth = firstMonth;
    }

    if (globalMinMonth == null) return Results.Ok(new List<object>());

    var cursor = new DateTime(int.Parse(globalMinMonth[..4]), int.Parse(globalMinMonth[5..7]), 1);
    var end = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
    var lastKnown = new (double borc, double odeme, double bal)[perMember.Count];
    var list = new List<object>();
    while (cursor <= end)
    {
        var mk = cursor.ToString("yyyy-MM");
        double tBorc = 0, tOdeme = 0, tBal = 0;
        for (int i = 0; i < perMember.Count; i++)
        {
            if (perMember[i].TryGetValue(mk, out var v)) lastKnown[i] = v;
            tBorc += lastKnown[i].borc; tOdeme += lastKnown[i].odeme; tBal += lastKnown[i].bal;
        }
        list.Add(new { month = mk, borc = tBorc, odeme = tOdeme, kalan = tBal });
        cursor = cursor.AddMonths(1);
    }
    return Results.Ok(list);
});

// -- Üye listesi (bakiyelerle) --
app.MapGet("/api/users", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var periods = Ledger.LoadPeriods(con);
    var list = new List<object>();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,kod,name,username,email,is_admin,phone,address FROM users ORDER BY is_admin DESC, kod, name";
    using var r = cmd.ExecuteReader();
    var ids = new List<(long id, string kod, string name, string username, string email, bool admin, string phone, string address)>();
    while (r.Read())
        ids.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2), r.GetString(3),
                 r.IsDBNull(4) ? "" : r.GetString(4), r.GetInt64(5) == 1,
                 r.IsDBNull(6) ? "" : r.GetString(6), r.IsDBNull(7) ? "" : r.GetString(7)));
    r.Close();
    foreach (var u in ids)
    {
        double? bal = null; double? paymentRatio = null;
        if (!u.admin)
        {
            var L = Ledger.ForUser(con, u.id, periods);
            bal = L.Bal;
            paymentRatio = L.TBorc > 0.005 ? L.TOdeme / L.TBorc * 100 : (double?)null;
        }
        list.Add(new { u.id, u.kod, u.name, u.username, u.email, isAdmin = u.admin, balance = bal, paymentRatio, u.phone, u.address });
    }
    return Results.Ok(list);
});

// -- Üye oluştur --
app.MapPost("/api/users", (HttpContext ctx, UserReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
        return Results.BadRequest(new { error = "Ad, kullanıcı adı ve şifre zorunludur." });
    using var con = Db.Open();
    using (var chk = con.CreateCommand())
    {
        chk.CommandText = "SELECT COUNT(*) FROM users WHERE username=$u";
        chk.Parameters.AddWithValue("$u", req.Username!);
        if (Convert.ToInt64(chk.ExecuteScalar()) > 0)
            return Results.BadRequest(new { error = "Bu kullanıcı adı zaten kullanılıyor." });
    }
    var (hash, salt) = Auth.HashPassword(req.Password!);
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO users(kod,name,username,pass_hash,pass_salt,email,is_admin,phone,address)
                        VALUES($k,$n,$u,$h,$s,$e,$a,$ph,$ad)";
    cmd.Parameters.AddWithValue("$k", (object?)req.Kod ?? "");
    cmd.Parameters.AddWithValue("$n", req.Name!);
    cmd.Parameters.AddWithValue("$u", req.Username!);
    cmd.Parameters.AddWithValue("$h", hash);
    cmd.Parameters.AddWithValue("$s", salt);
    cmd.Parameters.AddWithValue("$e", (object?)req.Email ?? "");
    cmd.Parameters.AddWithValue("$a", req.IsAdmin ? 1 : 0);
    cmd.Parameters.AddWithValue("$ph", (object?)req.Phone ?? "");
    cmd.Parameters.AddWithValue("$ad", (object?)req.Address ?? "");
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Üye güncelle --
app.MapPut("/api/users/{id:long}", (HttpContext ctx, long id, UserReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Username))
        return Results.BadRequest(new { error = "Ad ve kullanıcı adı zorunludur." });
    using var con = Db.Open();
    using (var chk = con.CreateCommand())
    {
        chk.CommandText = "SELECT COUNT(*) FROM users WHERE username=$u AND id<>$id";
        chk.Parameters.AddWithValue("$u", req.Username!);
        chk.Parameters.AddWithValue("$id", id);
        if (Convert.ToInt64(chk.ExecuteScalar()) > 0)
            return Results.BadRequest(new { error = "Bu kullanıcı adı zaten kullanılıyor." });
    }
    using var cmd = con.CreateCommand();
    if (!string.IsNullOrWhiteSpace(req.Password))
    {
        var (hash, salt) = Auth.HashPassword(req.Password!);
        cmd.CommandText = "UPDATE users SET kod=$k,name=$n,username=$u,email=$e,is_admin=$a,phone=$ph,address=$ad,pass_hash=$h,pass_salt=$s WHERE id=$id";
        cmd.Parameters.AddWithValue("$h", hash);
        cmd.Parameters.AddWithValue("$s", salt);
    }
    else
    {
        cmd.CommandText = "UPDATE users SET kod=$k,name=$n,username=$u,email=$e,is_admin=$a,phone=$ph,address=$ad WHERE id=$id";
    }
    cmd.Parameters.AddWithValue("$k", (object?)req.Kod ?? "");
    cmd.Parameters.AddWithValue("$n", req.Name!);
    cmd.Parameters.AddWithValue("$u", req.Username!);
    cmd.Parameters.AddWithValue("$e", (object?)req.Email ?? "");
    cmd.Parameters.AddWithValue("$a", req.IsAdmin ? 1 : 0);
    cmd.Parameters.AddWithValue("$ph", (object?)req.Phone ?? "");
    cmd.Parameters.AddWithValue("$ad", (object?)req.Address ?? "");
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Üye sil --
app.MapDelete("/api/users/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out var p); if (err != null) return err;
    if (id == p.UserId) return Results.BadRequest(new { error = "Kendi hesabınızı silemezsiniz." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM users WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Bir üyenin ham işlemleri --
app.MapGet("/api/users/{id:long}/transactions", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,kind,date,amount,type,description FROM transactions WHERE user_id=$u ORDER BY date DESC, id DESC";
    cmd.Parameters.AddWithValue("$u", id);
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0),
            kind = r.GetString(1),
            date = r.GetString(2),
            amount = r.GetDouble(3),
            type = r.IsDBNull(4) ? "" : r.GetString(4),
            description = r.IsDBNull(5) ? "" : r.GetString(5)
        });
    return Results.Ok(list);
});

// -- Bir üyenin hesaplanmış defteri (admin görüntüleme) --
app.MapGet("/api/users/{id:long}/ledger", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var L = Ledger.ForUser(con, id, Ledger.LoadPeriods(con));
    return Results.Ok(new { rows = L.Rows, totals = new { borc = L.TBorc, odeme = L.TOdeme, faiz = L.TFaiz, bakiye = L.Bal } });
});

// -- İşlem ekle (borç/ödeme) --
app.MapPost("/api/transactions", (HttpContext ctx, TxReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.Kind != "borc" && req.Kind != "odeme") return Results.BadRequest(new { error = "Geçersiz işlem türü." });
    if (req.Date == null || !ValidDate(req.Date)) return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (!(req.Amount > 0)) return Results.BadRequest(new { error = "Tutar sıfırdan büyük olmalı." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO transactions(user_id,kind,date,amount,type,description,created_at)
                        VALUES($u,$k,$d,$a,$t,$desc,$c)";
    cmd.Parameters.AddWithValue("$u", req.UserId);
    cmd.Parameters.AddWithValue("$k", req.Kind);
    cmd.Parameters.AddWithValue("$d", req.Date);
    cmd.Parameters.AddWithValue("$a", req.Amount);
    cmd.Parameters.AddWithValue("$t", (object?)req.Type ?? "");
    cmd.Parameters.AddWithValue("$desc", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.ExecuteNonQuery();
    if (req.Kind == "odeme") Receipts.EnsureReceiptNo(con, Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")));
    return Results.Ok(new { ok = true });
});

// -- İşlem sil --
app.MapDelete("/api/transactions/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM transactions WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Toplu borçlandırma --
app.MapPost("/api/bulk-debt", (HttpContext ctx, BulkReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.Date == null || !ValidDate(req.Date)) return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (!(req.Amount > 0)) return Results.BadRequest(new { error = "Tutar sıfırdan büyük olmalı." });
    using var con = Db.Open();
    int count = BulkDebt.ApplyToAllMembers(con, req.Date, req.Amount, req.Type, req.Description);
    return Results.Ok(new { ok = true, count });
});

// -- Zamanlanmış toplu borçlandırma: liste --
app.MapGet("/api/scheduled-bulk-debts", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,date,amount,type,description FROM scheduled_bulk_debts ORDER BY date";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0), date = r.GetString(1), amount = r.GetDouble(2),
            type = r.IsDBNull(3) ? "" : r.GetString(3), description = r.IsDBNull(4) ? "" : r.GetString(4)
        });
    return Results.Ok(list);
});

// -- Zamanlanmış toplu borçlandırma: ileri tarihli kayıt ekle (geçmiş tarih reddedilir) --
app.MapPost("/api/scheduled-bulk-debts", (HttpContext ctx, BulkReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.Date == null || !ValidDate(req.Date)) return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (!(req.Amount > 0)) return Results.BadRequest(new { error = "Tutar sıfırdan büyük olmalı." });
    if (string.CompareOrdinal(req.Date, DateTime.Now.ToString("yyyy-MM-dd")) < 0)
        return Results.BadRequest(new { error = "Geçmiş tarihli işlem yapılamaz." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO scheduled_bulk_debts(date,amount,type,description,created_at)
                        VALUES($d,$a,$t,$desc,$c)";
    cmd.Parameters.AddWithValue("$d", req.Date);
    cmd.Parameters.AddWithValue("$a", req.Amount);
    cmd.Parameters.AddWithValue("$t", (object?)req.Type ?? "");
    cmd.Parameters.AddWithValue("$desc", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.ExecuteNonQuery();
    long id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()"));
    return Results.Ok(new { ok = true, id });
});

// -- Zamanlanmış toplu borçlandırma: henüz işlenmemiş kaydı iptal et --
app.MapDelete("/api/scheduled-bulk-debts/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM scheduled_bulk_debts WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Parametreler: faiz oranı listesi (tarih aralığına göre) --
app.MapGet("/api/params", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var list = new List<object>();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,start_date,end_date,rate FROM params ORDER BY start_date";
    using var r = cmd.ExecuteReader();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), startDate = r.GetString(1), endDate = r.GetString(2), rate = r.GetDouble(3) });
    return Results.Ok(list);
});

app.MapPost("/api/params", (HttpContext ctx, ParamRateReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.StartDate == null || !ValidDate(req.StartDate) || req.EndDate == null || !ValidDate(req.EndDate))
        return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (string.CompareOrdinal(req.StartDate, req.EndDate) > 0)
        return Results.BadRequest(new { error = "Başlangıç tarihi, bitiş tarihinden sonra olamaz." });
    if (!(req.Rate >= 0)) return Results.BadRequest(new { error = "Geçersiz oran." });
    using var con = Db.Open();
    var ov = FindRateOverlap(con, req.StartDate, req.EndDate, null);
    if (ov != null)
        return Results.BadRequest(new { error = $"Bu tarih aralığı, {FormatTrDate(ov.Value.Start)} - {FormatTrDate(ov.Value.End)} tarihli mevcut faiz oranı tanımıyla çakışıyor. Önce o tanımı düzenleyin veya silin." });
    using var cmd = con.CreateCommand();
    cmd.CommandText = "INSERT INTO params(start_date,end_date,rate) VALUES($s,$e,$r)";
    cmd.Parameters.AddWithValue("$s", req.StartDate);
    cmd.Parameters.AddWithValue("$e", req.EndDate);
    cmd.Parameters.AddWithValue("$r", req.Rate);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

app.MapPut("/api/params/{id:long}", (HttpContext ctx, long id, ParamRateReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.StartDate == null || !ValidDate(req.StartDate) || req.EndDate == null || !ValidDate(req.EndDate))
        return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (string.CompareOrdinal(req.StartDate, req.EndDate) > 0)
        return Results.BadRequest(new { error = "Başlangıç tarihi, bitiş tarihinden sonra olamaz." });
    if (!(req.Rate >= 0)) return Results.BadRequest(new { error = "Geçersiz oran." });
    using var con = Db.Open();
    var ov = FindRateOverlap(con, req.StartDate, req.EndDate, id);
    if (ov != null)
        return Results.BadRequest(new { error = $"Bu tarih aralığı, {FormatTrDate(ov.Value.Start)} - {FormatTrDate(ov.Value.End)} tarihli mevcut faiz oranı tanımıyla çakışıyor. Önce o tanımı düzenleyin veya silin." });
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE params SET start_date=$s,end_date=$e,rate=$r WHERE id=$id";
    cmd.Parameters.AddWithValue("$s", req.StartDate);
    cmd.Parameters.AddWithValue("$e", req.EndDate);
    cmd.Parameters.AddWithValue("$r", req.Rate);
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

app.MapDelete("/api/params/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM params WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Hareket tipleri (borç/ödeme girişinde seçilebilen sabit tip listesi) --
app.MapGet("/api/tx-types", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var list = new List<object>();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,name,kind FROM tx_types ORDER BY kind, name";
    using var r = cmd.ExecuteReader();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), name = r.GetString(1), kind = r.GetString(2) });
    return Results.Ok(list);
});

app.MapPost("/api/tx-types", (HttpContext ctx, TxTypeReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Hareket tipi adı zorunludur." });
    if (req.Kind != "borc" && req.Kind != "odeme") return Results.BadRequest(new { error = "Tür 'Borç' veya 'Ödeme' olmalıdır." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "INSERT INTO tx_types(name,kind) VALUES($n,$k)";
    cmd.Parameters.AddWithValue("$n", req.Name!.Trim());
    cmd.Parameters.AddWithValue("$k", req.Kind);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

app.MapPut("/api/tx-types/{id:long}", (HttpContext ctx, long id, TxTypeReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Hareket tipi adı zorunludur." });
    if (req.Kind != "borc" && req.Kind != "odeme") return Results.BadRequest(new { error = "Tür 'Borç' veya 'Ödeme' olmalıdır." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE tx_types SET name=$n,kind=$k WHERE id=$id";
    cmd.Parameters.AddWithValue("$n", req.Name!.Trim());
    cmd.Parameters.AddWithValue("$k", req.Kind);
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

app.MapDelete("/api/tx-types/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM tx_types WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// ============ CRM: GÖREVLENDİRİLENLER VE GÖREVLER ============
var ValidPriorities = new[] { "cok_onemli", "onemli", "zaman_bagimsiz" };
var ValidTaskStatuses = new[] { "acik", "kapali" };
string CrmFilesDir() { var d = Path.Combine(app.Environment.ContentRootPath, "crm_files"); Directory.CreateDirectory(d); return d; }

// -- Görevlendirilenler listesi --
app.MapGet("/api/crm-assignees", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT a.id,a.name,a.color,a.user_id,u.name,u.kod
                        FROM crm_assignees a LEFT JOIN users u ON u.id=a.user_id
                        ORDER BY a.name";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0), name = r.GetString(1), color = r.GetString(2),
            userId = r.IsDBNull(3) ? (long?)null : r.GetInt64(3),
            userName = r.IsDBNull(4) ? null : r.GetString(4),
            userKod = r.IsDBNull(5) ? null : r.GetString(5)
        });
    return Results.Ok(list);
});

// -- Görevlendirilen ekle --
app.MapPost("/api/crm-assignees", (HttpContext ctx, CrmAssigneeReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Ad zorunludur." });
    using var con = Db.Open();
    string now = DateTime.UtcNow.ToString("o");
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO crm_assignees(name,color,user_id,created_at,updated_at) VALUES($n,$c,$u,$t,$t)";
    cmd.Parameters.AddWithValue("$n", req.Name.Trim());
    cmd.Parameters.AddWithValue("$c", string.IsNullOrWhiteSpace(req.Color) ? "#4f7cf0" : req.Color);
    cmd.Parameters.AddWithValue("$u", (object?)req.UserId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$t", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});

// -- Görevlendirilen güncelle --
app.MapPut("/api/crm-assignees/{id:long}", (HttpContext ctx, long id, CrmAssigneeReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Ad zorunludur." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE crm_assignees SET name=$n,color=$c,user_id=$u,updated_at=$t WHERE id=$id";
    cmd.Parameters.AddWithValue("$n", req.Name.Trim());
    cmd.Parameters.AddWithValue("$c", string.IsNullOrWhiteSpace(req.Color) ? "#4f7cf0" : req.Color);
    cmd.Parameters.AddWithValue("$u", (object?)req.UserId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Görevlendirilen sil --
app.MapDelete("/api/crm-assignees/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM crm_assignees WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Görev listesi (isMine: atanan kişi giriş yapan yöneticiyle ilişkiliyse true) --
app.MapGet("/api/crm-tasks", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out var p); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT t.id,t.title,t.description,t.priority,t.assignee_id,t.due_date,t.status,t.closed_at,
                                t.created_at,t.updated_at,a.name,a.color,a.user_id
                        FROM crm_tasks t LEFT JOIN crm_assignees a ON a.id=t.assignee_id
                        ORDER BY (t.status='acik') DESC, t.due_date IS NULL, t.due_date, t.id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
    {
        long? assigneeUserId = r.IsDBNull(12) ? (long?)null : r.GetInt64(12);
        list.Add(new
        {
            id = r.GetInt64(0), title = r.GetString(1), description = r.IsDBNull(2) ? "" : r.GetString(2),
            priority = r.GetString(3), assigneeId = r.IsDBNull(4) ? (long?)null : r.GetInt64(4),
            dueDate = r.IsDBNull(5) ? null : r.GetString(5), status = r.GetString(6),
            closedAt = r.IsDBNull(7) ? null : r.GetString(7),
            createdAt = r.GetString(8), updatedAt = r.GetString(9),
            assigneeName = r.IsDBNull(10) ? null : r.GetString(10),
            assigneeColor = r.IsDBNull(11) ? null : r.GetString(11),
            isMine = assigneeUserId != null && assigneeUserId == p.UserId
        });
    }
    return Results.Ok(list);
});

// -- Görev ekle --
app.MapPost("/api/crm-tasks", (HttpContext ctx, CrmTaskReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Title)) return Results.BadRequest(new { error = "Başlık zorunludur." });
    if (req.Priority == null || !ValidPriorities.Contains(req.Priority)) return Results.BadRequest(new { error = "Geçersiz önem seviyesi." });
    if (req.AssigneeId == null) return Results.BadRequest(new { error = "Görevlendirilen seçimi zorunludur." });
    if (!string.IsNullOrWhiteSpace(req.DueDate) && !ValidDate(req.DueDate)) return Results.BadRequest(new { error = "Geçersiz tarih." });
    using var con = Db.Open();
    string now = DateTime.UtcNow.ToString("o");
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO crm_tasks(title,description,priority,assignee_id,due_date,status,created_at,updated_at)
                        VALUES($ti,$d,$p,$a,$due,'acik',$c,$c)";
    cmd.Parameters.AddWithValue("$ti", req.Title.Trim());
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$p", req.Priority);
    cmd.Parameters.AddWithValue("$a", (object?)req.AssigneeId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$due", string.IsNullOrWhiteSpace(req.DueDate) ? DBNull.Value : req.DueDate);
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});

// -- Görev güncelle (durum değişikliği -kapat/yeniden aç- de bu uç üzerinden yapılır) --
app.MapPut("/api/crm-tasks/{id:long}", (HttpContext ctx, long id, CrmTaskReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Title)) return Results.BadRequest(new { error = "Başlık zorunludur." });
    if (req.Priority == null || !ValidPriorities.Contains(req.Priority)) return Results.BadRequest(new { error = "Geçersiz önem seviyesi." });
    if (req.AssigneeId == null) return Results.BadRequest(new { error = "Görevlendirilen seçimi zorunludur." });
    if (!string.IsNullOrWhiteSpace(req.DueDate) && !ValidDate(req.DueDate)) return Results.BadRequest(new { error = "Geçersiz tarih." });
    if (req.Status == null || !ValidTaskStatuses.Contains(req.Status)) return Results.BadRequest(new { error = "Geçersiz durum." });
    using var con = Db.Open();
    string? currentStatus = null, currentClosedAt = null;
    using (var chk = con.CreateCommand())
    {
        chk.CommandText = "SELECT status,closed_at FROM crm_tasks WHERE id=$id";
        chk.Parameters.AddWithValue("$id", id);
        using var r = chk.ExecuteReader();
        if (!r.Read()) return Results.NotFound(new { error = "Görev bulunamadı." });
        currentStatus = r.GetString(0); currentClosedAt = r.IsDBNull(1) ? null : r.GetString(1);
    }
    string? closedAt = req.Status == "kapali" ? (currentStatus == "kapali" ? currentClosedAt : DateTime.UtcNow.ToString("o")) : null;
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE crm_tasks SET title=$ti,description=$d,priority=$p,assignee_id=$a,due_date=$due,
                        status=$s,closed_at=$cl,updated_at=$t WHERE id=$id";
    cmd.Parameters.AddWithValue("$ti", req.Title.Trim());
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$p", req.Priority);
    cmd.Parameters.AddWithValue("$a", (object?)req.AssigneeId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$due", string.IsNullOrWhiteSpace(req.DueDate) ? DBNull.Value : req.DueDate);
    cmd.Parameters.AddWithValue("$s", req.Status);
    cmd.Parameters.AddWithValue("$cl", (object?)closedAt ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Görev sil (ekli dosyalar diskten de silinir) --
app.MapDelete("/api/crm-tasks/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var files = new List<string>();
    using (var q = con.CreateCommand())
    {
        q.CommandText = "SELECT stored_name FROM crm_task_files WHERE task_id=$id";
        q.Parameters.AddWithValue("$id", id);
        using var r = q.ExecuteReader();
        while (r.Read()) files.Add(r.GetString(0));
    }
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "DELETE FROM crm_tasks WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
    foreach (var f in files)
    {
        var path = Path.Combine(CrmFilesDir(), f);
        if (File.Exists(path)) File.Delete(path);
    }
    return Results.Ok(new { ok = true });
});

// -- Bir görevin ekli dosyaları --
app.MapGet("/api/crm-tasks/{taskId:long}/files", (HttpContext ctx, long taskId) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,original_name,content_type,size,uploaded_at FROM crm_task_files WHERE task_id=$t ORDER BY uploaded_at";
    cmd.Parameters.AddWithValue("$t", taskId);
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), name = r.GetString(1), contentType = r.IsDBNull(2) ? "" : r.GetString(2), size = r.GetInt64(3), uploadedAt = r.GetString(4) });
    return Results.Ok(list);
});

// -- Göreve dosya ekle (görsel/belge) --
app.MapPost("/api/crm-tasks/{taskId:long}/files", async (HttpContext ctx, long taskId, IFormFile file) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Dosya seçilmedi." });
    if (file.Length > 20 * 1024 * 1024) return Results.BadRequest(new { error = "Dosya 20MB'tan büyük olamaz." });
    using var con = Db.Open();
    using (var chk = con.CreateCommand())
    {
        chk.CommandText = "SELECT COUNT(*) FROM crm_tasks WHERE id=$id";
        chk.Parameters.AddWithValue("$id", taskId);
        if (Convert.ToInt64(chk.ExecuteScalar()) == 0) return Results.NotFound(new { error = "Görev bulunamadı." });
    }
    string ext = Path.GetExtension(file.FileName);
    string storedName = Guid.NewGuid().ToString("N") + ext;
    using (var fs = new FileStream(Path.Combine(CrmFilesDir(), storedName), FileMode.Create))
        await file.CopyToAsync(fs);
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"INSERT INTO crm_task_files(task_id,stored_name,original_name,content_type,size,uploaded_at)
                        VALUES($t,$sn,$on,$ct,$sz,$u)";
    cmd.Parameters.AddWithValue("$t", taskId);
    cmd.Parameters.AddWithValue("$sn", storedName);
    cmd.Parameters.AddWithValue("$on", file.FileName);
    cmd.Parameters.AddWithValue("$ct", file.ContentType ?? "");
    cmd.Parameters.AddWithValue("$sz", file.Length);
    cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
}).DisableAntiforgery();

// -- Ekli dosyayı indir --
app.MapGet("/api/crm-tasks/files/{fileId:long}", (HttpContext ctx, long fileId) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    string storedName, originalName, contentType;
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT stored_name,original_name,content_type FROM crm_task_files WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", fileId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return Results.NotFound(new { error = "Dosya bulunamadı." });
        storedName = r.GetString(0); originalName = r.GetString(1); contentType = r.IsDBNull(2) ? "" : r.GetString(2);
    }
    var path = Path.Combine(CrmFilesDir(), storedName);
    if (!File.Exists(path)) return Results.NotFound(new { error = "Dosya diskte bulunamadı." });
    return Results.File(path, string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType, originalName);
});

// -- Ekli dosyayı sil --
app.MapDelete("/api/crm-tasks/files/{fileId:long}", (HttpContext ctx, long fileId) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    string? storedName;
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT stored_name FROM crm_task_files WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", fileId);
        storedName = cmd.ExecuteScalar() as string;
    }
    if (storedName == null) return Results.NotFound(new { error = "Dosya bulunamadı." });
    using (var del = con.CreateCommand())
    {
        del.CommandText = "DELETE FROM crm_task_files WHERE id=$id";
        del.Parameters.AddWithValue("$id", fileId);
        del.ExecuteNonQuery();
    }
    var path = Path.Combine(CrmFilesDir(), storedName);
    if (File.Exists(path)) File.Delete(path);
    return Results.Ok(new { ok = true });
});

// ============ KOOPERATİF DAİRELERİ ============
var ValidRoomCounts = new[] { "1+1", "2+1", "3+1" };

// -- Daire listesi (üye adı/kodu ile birlikte) --
app.MapGet("/api/units", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT u.id,u.blok_daire,u.room_count,u.m2,u.price_2022,u.user_id,m.name,m.kod
                        FROM units u LEFT JOIN users m ON m.id=u.user_id
                        ORDER BY u.blok_daire";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0),
            blokDaire = r.GetString(1),
            roomCount = r.GetString(2),
            m2 = r.IsDBNull(3) ? (double?)null : r.GetDouble(3),
            price2022 = r.IsDBNull(4) ? (double?)null : r.GetDouble(4),
            userId = r.IsDBNull(5) ? (long?)null : r.GetInt64(5),
            memberName = r.IsDBNull(6) ? "KOOPERATİF" : r.GetString(6),
            memberKod = r.IsDBNull(7) ? "" : r.GetString(7)
        });
    return Results.Ok(list);
});

// -- Daire ekle --
app.MapPost("/api/units", (HttpContext ctx, UnitReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.BlokDaire)) return Results.BadRequest(new { error = "Blok/Daire bilgisi zorunludur." });
    if (!ValidRoomCounts.Contains(req.RoomCount)) return Results.BadRequest(new { error = "Geçersiz oda sayısı." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    string now = DateTime.UtcNow.ToString("o");
    cmd.CommandText = @"INSERT INTO units(blok_daire,room_count,m2,price_2022,user_id,created_at,updated_at)
                        VALUES($b,$r,$m,$p,$u,$c,$c)";
    cmd.Parameters.AddWithValue("$b", req.BlokDaire.Trim());
    cmd.Parameters.AddWithValue("$r", req.RoomCount);
    cmd.Parameters.AddWithValue("$m", (object?)req.M2 ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$p", (object?)req.Price2022 ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$u", (object?)req.UserId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});

// -- Daire güncelle --
app.MapPut("/api/units/{id:long}", (HttpContext ctx, long id, UnitReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.BlokDaire)) return Results.BadRequest(new { error = "Blok/Daire bilgisi zorunludur." });
    if (!ValidRoomCounts.Contains(req.RoomCount)) return Results.BadRequest(new { error = "Geçersiz oda sayısı." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE units SET blok_daire=$b, room_count=$r, m2=$m, price_2022=$p, user_id=$u, updated_at=$c WHERE id=$id";
    cmd.Parameters.AddWithValue("$b", req.BlokDaire.Trim());
    cmd.Parameters.AddWithValue("$r", req.RoomCount);
    cmd.Parameters.AddWithValue("$m", (object?)req.M2 ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$p", (object?)req.Price2022 ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$u", (object?)req.UserId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Daire sil --
app.MapDelete("/api/units/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM units WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Üyenin kendi dairelerini görmesi (Oda Sayısı / m2 / Daire Fiyatı) --
app.MapGet("/api/me/units", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT blok_daire,room_count,m2,price_2022 FROM units WHERE user_id=$id ORDER BY blok_daire";
    cmd.Parameters.AddWithValue("$id", p.UserId);
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            blokDaire = r.GetString(0),
            roomCount = r.GetString(1),
            m2 = r.IsDBNull(2) ? (double?)null : r.GetDouble(2),
            price2022 = r.IsDBNull(3) ? (double?)null : r.GetDouble(3)
        });
    return Results.Ok(list);
});

// -- Üyelerin görebileceği salt okunur kooperatif mali bilgileri (gider/borç/demirbaş) --
app.MapGet("/api/me/expenses", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT expense_date,expense_amount,invoice_no,description FROM expenses ORDER BY expense_date DESC, id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            expenseDate = r.GetString(0), expenseAmount = r.GetDouble(1),
            invoiceNo = r.IsDBNull(2) ? "" : r.GetString(2), description = r.IsDBNull(3) ? "" : r.GetString(3)
        });
    return Results.Ok(list);
});
app.MapGet("/api/me/coop-debts", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT creditor,description,amount,updated_at FROM coop_debts ORDER BY updated_at DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { creditor = r.GetString(0), description = r.IsDBNull(1) ? "" : r.GetString(1), amount = r.GetDouble(2), updatedAt = r.GetString(3) });
    return Results.Ok(list);
});
app.MapGet("/api/me/fixed-assets", (HttpContext ctx) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT name,quantity,purchase_date,purchase_amount FROM fixed_assets ORDER BY purchase_date DESC, id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { name = r.GetString(0), quantity = r.GetDouble(1), purchaseDate = r.GetString(2), purchaseAmount = r.GetDouble(3) });
    return Results.Ok(list);
});

// ============ GİDER TAKİBİ ============
app.MapGet("/api/expenses", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT id,payment_date,payment_amount,expense_date,invoice_no,description,expense_amount
                        FROM expenses ORDER BY expense_date DESC, id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0), paymentDate = r.GetString(1), paymentAmount = r.GetDouble(2),
            expenseDate = r.GetString(3), invoiceNo = r.IsDBNull(4) ? "" : r.GetString(4),
            description = r.IsDBNull(5) ? "" : r.GetString(5), expenseAmount = r.GetDouble(6)
        });
    return Results.Ok(list);
});
app.MapPost("/api/expenses", (HttpContext ctx, ExpenseReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (!ValidDate(req.PaymentDate ?? "") || !ValidDate(req.ExpenseDate ?? "")) return Results.BadRequest(new { error = "Geçersiz tarih." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    string now = DateTime.UtcNow.ToString("o");
    cmd.CommandText = @"INSERT INTO expenses(payment_date,payment_amount,expense_date,invoice_no,description,expense_amount,created_at,updated_at)
                        VALUES($pd,$pa,$ed,$inv,$desc,$ea,$c,$c)";
    cmd.Parameters.AddWithValue("$pd", req.PaymentDate);
    cmd.Parameters.AddWithValue("$pa", req.PaymentAmount);
    cmd.Parameters.AddWithValue("$ed", req.ExpenseDate);
    cmd.Parameters.AddWithValue("$inv", (object?)req.InvoiceNo ?? "");
    cmd.Parameters.AddWithValue("$desc", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$ea", req.ExpenseAmount);
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});
app.MapPut("/api/expenses/{id:long}", (HttpContext ctx, long id, ExpenseReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (!ValidDate(req.PaymentDate ?? "") || !ValidDate(req.ExpenseDate ?? "")) return Results.BadRequest(new { error = "Geçersiz tarih." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE expenses SET payment_date=$pd, payment_amount=$pa, expense_date=$ed,
                        invoice_no=$inv, description=$desc, expense_amount=$ea, updated_at=$c WHERE id=$id";
    cmd.Parameters.AddWithValue("$pd", req.PaymentDate);
    cmd.Parameters.AddWithValue("$pa", req.PaymentAmount);
    cmd.Parameters.AddWithValue("$ed", req.ExpenseDate);
    cmd.Parameters.AddWithValue("$inv", (object?)req.InvoiceNo ?? "");
    cmd.Parameters.AddWithValue("$desc", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$ea", req.ExpenseAmount);
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});
app.MapDelete("/api/expenses/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM expenses WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// ============ KOOPERATİF BORÇLARI ============
app.MapGet("/api/coop-debts", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,creditor,description,amount,updated_at FROM coop_debts ORDER BY updated_at DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0), creditor = r.GetString(1), description = r.IsDBNull(2) ? "" : r.GetString(2),
            amount = r.GetDouble(3), updatedAt = r.GetString(4)
        });
    return Results.Ok(list);
});
app.MapPost("/api/coop-debts", (HttpContext ctx, CoopDebtReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Creditor)) return Results.BadRequest(new { error = "Alacaklı zorunludur." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    string now = DateTime.UtcNow.ToString("o");
    cmd.CommandText = "INSERT INTO coop_debts(creditor,description,amount,created_at,updated_at) VALUES($cr,$d,$a,$c,$c)";
    cmd.Parameters.AddWithValue("$cr", req.Creditor.Trim());
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$a", req.Amount);
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});
app.MapPut("/api/coop-debts/{id:long}", (HttpContext ctx, long id, CoopDebtReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Creditor)) return Results.BadRequest(new { error = "Alacaklı zorunludur." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE coop_debts SET creditor=$cr, description=$d, amount=$a, updated_at=$c WHERE id=$id";
    cmd.Parameters.AddWithValue("$cr", req.Creditor.Trim());
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$a", req.Amount);
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});
app.MapDelete("/api/coop-debts/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM coop_debts WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// ============ DEMİRBAŞ LİSTESİ ============
app.MapGet("/api/fixed-assets", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT id,name,quantity,purchase_date,purchase_amount,description
                        FROM fixed_assets ORDER BY purchase_date DESC, id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0), name = r.GetString(1), quantity = r.GetDouble(2),
            purchaseDate = r.GetString(3), purchaseAmount = r.GetDouble(4), description = r.IsDBNull(5) ? "" : r.GetString(5)
        });
    return Results.Ok(list);
});
app.MapPost("/api/fixed-assets", (HttpContext ctx, FixedAssetReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Demirbaş adı zorunludur." });
    if (!ValidDate(req.PurchaseDate ?? "")) return Results.BadRequest(new { error = "Geçersiz tarih." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    string now = DateTime.UtcNow.ToString("o");
    cmd.CommandText = @"INSERT INTO fixed_assets(name,quantity,purchase_date,purchase_amount,description,created_at,updated_at)
                        VALUES($n,$q,$pd,$pa,$d,$c,$c)";
    cmd.Parameters.AddWithValue("$n", req.Name.Trim());
    cmd.Parameters.AddWithValue("$q", req.Quantity);
    cmd.Parameters.AddWithValue("$pd", req.PurchaseDate);
    cmd.Parameters.AddWithValue("$pa", req.PurchaseAmount);
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});
app.MapPut("/api/fixed-assets/{id:long}", (HttpContext ctx, long id, FixedAssetReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Demirbaş adı zorunludur." });
    if (!ValidDate(req.PurchaseDate ?? "")) return Results.BadRequest(new { error = "Geçersiz tarih." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE fixed_assets SET name=$n, quantity=$q, purchase_date=$pd, purchase_amount=$pa,
                        description=$d, updated_at=$c WHERE id=$id";
    cmd.Parameters.AddWithValue("$n", req.Name.Trim());
    cmd.Parameters.AddWithValue("$q", req.Quantity);
    cmd.Parameters.AddWithValue("$pd", req.PurchaseDate);
    cmd.Parameters.AddWithValue("$pa", req.PurchaseAmount);
    cmd.Parameters.AddWithValue("$d", (object?)req.Description ?? "");
    cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});
app.MapDelete("/api/fixed-assets/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM fixed_assets WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Üye iletişim bilgisi değişiklik geçmişi (admin) --
app.MapGet("/api/contact-changes", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT id,user_id,kod,name,old_email,old_phone,old_address,new_email,new_phone,new_address,changed_at
                        FROM contact_change_log ORDER BY changed_at DESC, id DESC";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new
        {
            id = r.GetInt64(0),
            userId = r.GetInt64(1),
            kod = r.IsDBNull(2) ? "" : r.GetString(2),
            name = r.GetString(3),
            oldEmail = r.IsDBNull(4) ? "" : r.GetString(4),
            oldPhone = r.IsDBNull(5) ? "" : r.GetString(5),
            oldAddress = r.IsDBNull(6) ? "" : r.GetString(6),
            newEmail = r.IsDBNull(7) ? "" : r.GetString(7),
            newPhone = r.IsDBNull(8) ? "" : r.GetString(8),
            newAddress = r.IsDBNull(9) ? "" : r.GetString(9),
            changedAt = r.GetString(10)
        });
    return Results.Ok(list);
});

// -- Excel: özet --
app.MapGet("/api/export/summary", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var bytes = Excel.Summary(con, Ledger.LoadPeriods(con));
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "uye-ozet.xlsx");
});

// -- Excel: toplu ödeme yükleme şablonu --
app.MapGet("/api/bulk-payment-template", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var bytes = Excel.BulkPaymentTemplate(con);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "toplu-odeme-sablonu.xlsx");
});

// -- Toplu ödeme: Excel dosyasını işler, satır satır ödeme kaydı oluşturur --
app.MapPost("/api/bulk-payment-upload", async (HttpContext ctx, IFormFile file) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Dosya seçilmedi." });

    List<Excel.BulkPayRow> rows;
    try
    {
        using var stream = file.OpenReadStream();
        rows = Excel.ParseBulkPaymentSheet(stream);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = "Excel dosyası okunamadı: " + ex.Message });
    }

    using var con = Db.Open();
    var kodMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT id,kod FROM users WHERE kod IS NOT NULL AND kod<>''";
        using var r = cmd.ExecuteReader();
        while (r.Read()) kodMap[r.GetString(1)] = r.GetInt64(0);
    }

    int success = 0;
    var errors = new List<object>();
    string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    string[] dateFormats = { "yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yyyy", "d.M.yyyy" };

    foreach (var row in rows)
    {
        string? reason = null;
        if (string.IsNullOrWhiteSpace(row.Kod))
            reason = "Üye kodu boş.";
        else if (!kodMap.TryGetValue(row.Kod, out var userId))
            reason = $"'{row.Kod}' koduyla eşleşen üye bulunamadı.";
        else if (!DateTime.TryParseExact((row.DateRaw ?? "").Trim(), dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            reason = $"Geçersiz tarih: '{row.DateRaw}'.";
        else if (!double.TryParse((row.AmountRaw ?? "").Replace(",", "."), NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) || amt <= 0)
            reason = $"Geçersiz tutar: '{row.AmountRaw}'.";
        else
        {
            try
            {
                using var ins = con.CreateCommand();
                ins.CommandText = @"INSERT INTO transactions(user_id,kind,date,amount,type,description,created_at)
                                     VALUES($u,'odeme',$d,$a,$t,$desc,$c)";
                ins.Parameters.AddWithValue("$u", userId);
                ins.Parameters.AddWithValue("$d", dt.ToString("yyyy-MM-dd"));
                ins.Parameters.AddWithValue("$a", amt);
                ins.Parameters.AddWithValue("$t", (object?)row.Type ?? "");
                ins.Parameters.AddWithValue("$desc", (object?)row.Desc ?? "");
                ins.Parameters.AddWithValue("$c", nowIso);
                ins.ExecuteNonQuery();
                Receipts.EnsureReceiptNo(con, Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")));
                success++;
            }
            catch (Exception ex) { reason = "Veritabanı hatası: " + ex.Message; }
        }

        if (reason != null)
            errors.Add(new { row = row.RowNum, kod = row.Kod, reason });
    }

    return Results.Ok(new { total = rows.Count, success, failed = errors.Count, errors });
}).DisableAntiforgery();

// ============ BANKA ÖDEME YÜKLE (ekstre → üye kodu tespiti) ============

// -- Banka ekstresi excel'ini okur, açıklama metninden üye kodunu tespit etmeye çalışır (önizleme, hiçbir kayıt yazılmaz) --
app.MapPost("/api/bank-upload/preview", async (HttpContext ctx, IFormFile file) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Dosya seçilmedi." });

    List<Excel.BankStmtRow> rows;
    try
    {
        using var stream = file.OpenReadStream();
        rows = Excel.ParseBankStatementSheet(stream);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = "Excel dosyası okunamadı: " + ex.Message });
    }

    using var con = Db.Open();
    var lk = BankMatch.BuildLookups(con);
    string defaultType = (Db.Scalar(con, "SELECT name FROM tx_types WHERE kind='odeme' AND name='AİDAT' LIMIT 1") as string)
        ?? (Db.Scalar(con, "SELECT name FROM tx_types WHERE kind='odeme' ORDER BY name LIMIT 1") as string) ?? "AİDAT";

    var outRows = new List<object>();
    foreach (var row in rows)
    {
        bool isIncoming = row.Amount is > 0;
        string kod; string reason;
        if (isIncoming)
        {
            var m = BankMatch.Match(row.Description, lk);
            kod = m.Kod ?? ""; reason = m.Reason;
        }
        else
        {
            kod = ""; reason = "Gelen tutar değil (harcama/gider satırı), üye ödemesi olarak değerlendirilmedi.";
        }

        outRows.Add(new
        {
            rowNum = row.RowNum,
            date = row.DateRaw,
            description = row.Description,
            amount = row.Amount,
            kod,
            type = defaultType,
            reason
        });
    }
    return Results.Ok(outRows);
}).DisableAntiforgery();

// -- Grid'deki (kullanıcı tarafından düzenlenmiş olabilecek) satırları ödeme kaydı olarak işler --
app.MapPost("/api/bank-upload/import", (HttpContext ctx, BankImportReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.Rows == null || req.Rows.Count == 0) return Results.BadRequest(new { error = "İşlenecek satır yok." });

    using var con = Db.Open();
    var kodMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT id,kod FROM users WHERE kod IS NOT NULL AND kod<>''";
        using var r = cmd.ExecuteReader();
        while (r.Read()) kodMap[r.GetString(1)] = r.GetInt64(0);
    }

    string[] dateFormats = { "yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yyyy", "d.M.yyyy" };
    string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    var results = new List<object>();

    foreach (var row in req.Rows)
    {
        string? reason = null;
        var kod = (row.Kod ?? "").Trim();
        if (kod.Length == 0)
            reason = "Üye kodu boş.";
        else if (!kodMap.TryGetValue(kod, out var userId))
            reason = $"'{kod}' koduyla eşleşen üye bulunamadı.";
        else if (!DateTime.TryParseExact((row.DateRaw ?? "").Trim(), dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            reason = $"Geçersiz tarih: '{row.DateRaw}'.";
        else if (row.Amount is not > 0)
            reason = $"Geçersiz tutar: '{row.Amount}'.";
        else
        {
            try
            {
                using var ins = con.CreateCommand();
                ins.CommandText = @"INSERT INTO transactions(user_id,kind,date,amount,type,description,created_at)
                                     VALUES($u,'odeme',$d,$a,$t,$desc,$c)";
                ins.Parameters.AddWithValue("$u", userId);
                ins.Parameters.AddWithValue("$d", dt.ToString("yyyy-MM-dd"));
                ins.Parameters.AddWithValue("$a", row.Amount!.Value);
                ins.Parameters.AddWithValue("$t", (object?)row.Type ?? "");
                ins.Parameters.AddWithValue("$desc", (object?)row.Description ?? "");
                ins.Parameters.AddWithValue("$c", nowIso);
                ins.ExecuteNonQuery();
                Receipts.EnsureReceiptNo(con, Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")));
            }
            catch (Exception ex) { reason = "Veritabanı hatası: " + ex.Message; }
        }

        results.Add(new { rowNum = row.RowNum, ok = reason == null, kod, reason });
    }

    return Results.Ok(new { results });
});

// -- Excel: tek üye --
app.MapGet("/api/export/member/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var bytes = Excel.MemberLedger(con, id, Ledger.LoadPeriods(con));
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "uye-defter.xlsx");
});

// -- Hatırlatma e-postaları gönder --
app.MapPost("/api/reminders/send", async (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var (cfg, subject, body) = Program.ReadMailSettings(con);
    var (sent, skipped, errors) = await Mailer.SendReminders(con, Ledger.LoadPeriods(con), cfg, subject, body);
    return Results.Ok(new { sent, skipped, errors });
});

// -- SMTP / hatırlatma e-posta şablonu ayarlarını getir --
app.MapGet("/api/mail-settings", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT smtp_host,smtp_port,smtp_user,smtp_password,smtp_from,smtp_from_name,smtp_use_starttls,reminder_subject,reminder_body
                        FROM mail_settings WHERE id=1";
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.NotFound();
    return Results.Ok(new
    {
        smtpHost = r.GetString(0),
        smtpPort = r.GetInt64(1),
        smtpUser = r.GetString(2),
        smtpPassword = r.GetString(3),
        smtpFrom = r.GetString(4),
        smtpFromName = r.GetString(5),
        smtpUseStartTls = r.GetInt64(6) == 1,
        reminderSubject = r.GetString(7),
        reminderBody = r.GetString(8)
    });
});

// -- SMTP / hatırlatma e-posta şablonu ayarlarını güncelle --
app.MapPut("/api/mail-settings", (HttpContext ctx, MailSettingsReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE mail_settings SET
                        smtp_host=$h, smtp_port=$p, smtp_user=$u, smtp_password=$pw,
                        smtp_from=$f, smtp_from_name=$fn, smtp_use_starttls=$tls,
                        reminder_subject=$s, reminder_body=$b WHERE id=1";
    cmd.Parameters.AddWithValue("$h", (object?)req.SmtpHost ?? "");
    cmd.Parameters.AddWithValue("$p", req.SmtpPort > 0 ? req.SmtpPort : 587);
    cmd.Parameters.AddWithValue("$u", (object?)req.SmtpUser ?? "");
    cmd.Parameters.AddWithValue("$pw", (object?)req.SmtpPassword ?? "");
    cmd.Parameters.AddWithValue("$f", (object?)req.SmtpFrom ?? "");
    cmd.Parameters.AddWithValue("$fn", (object?)req.SmtpFromName ?? "");
    cmd.Parameters.AddWithValue("$tls", req.SmtpUseStartTls ? 1 : 0);
    cmd.Parameters.AddWithValue("$s", (object?)req.ReminderSubject ?? "");
    cmd.Parameters.AddWithValue("$b", (object?)req.ReminderBody ?? "");
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Yapay Zeka Muhasebe Asistanı: ayarlar --
app.MapGet("/api/ai-settings", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT api_key, model FROM ai_settings WHERE id=1";
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.NotFound();
    return Results.Ok(new { apiKey = r.GetString(0), model = r.GetString(1) });
});

app.MapPut("/api/ai-settings", (HttpContext ctx, AiSettingsReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE ai_settings SET api_key=$k, model=$m WHERE id=1";
    cmd.Parameters.AddWithValue("$k", (object?)req.ApiKey ?? "");
    cmd.Parameters.AddWithValue("$m", string.IsNullOrWhiteSpace(req.Model) ? "claude-sonnet-5" : req.Model);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Yapay Zeka Muhasebe Asistanı: soru sor --
app.MapPost("/api/ai/ask", async (HttpContext ctx, AiAskReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Question)) return Results.BadRequest(new { error = "Soru boş olamaz." });

    using var con = Db.Open();
    string apiKey = "", model = "claude-sonnet-5";
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT api_key, model FROM ai_settings WHERE id=1";
        using var r = cmd.ExecuteReader();
        if (r.Read()) { apiKey = r.GetString(0); model = r.GetString(1); }
    }

    var context = AiAssistant.BuildContext(con);
    var result = await AiAssistant.AskAsync(apiKey, model, context, req.Question!);
    if (result.Error != null) return Results.BadRequest(new { error = result.Error });
    return Results.Ok(new { answer = result.Answer, tableTitle = result.TableTitle, columns = result.Columns, rows = result.Rows });
});

// -- Yapay Zeka raporu: Excel indir --
app.MapPost("/api/ai/export-excel", (HttpContext ctx, AiReportReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    var (cols, rows) = NormalizeReportRows(req.Columns, req.Rows);
    var bytes = Excel.GenericReport(req.Title ?? "Rapor", cols, rows);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "yz-rapor.xlsx");
});

// -- Yapay Zeka raporu: PDF indir --
app.MapPost("/api/ai/export-pdf", (HttpContext ctx, AiReportReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    var (cols, rows) = NormalizeReportRows(req.Columns, req.Rows);
    var bytes = Pdf.GenericReport(req.Title ?? "Rapor", req.Answer ?? "", cols, rows);
    return Results.File(bytes, "application/pdf", "yz-rapor.pdf");
});

// -- Yapay Zeka raporu: e-posta ile gönder --
app.MapPost("/api/ai/email", async (HttpContext ctx, AiEmailReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.To)) return Results.BadRequest(new { error = "Alıcı e-posta adresi zorunludur." });

    using var con = Db.Open();
    var (cfg, _, _) = Program.ReadMailSettings(con);
    var (cols, rows) = NormalizeReportRows(req.Columns, req.Rows);
    string title = req.Title ?? "Rapor";

    byte[] bytes; string fileName, mime;
    if (req.Format == "pdf")
    {
        bytes = Pdf.GenericReport(title, req.Answer ?? "", cols, rows);
        fileName = "yz-rapor.pdf"; mime = "application/pdf";
    }
    else
    {
        bytes = Excel.GenericReport(title, cols, rows);
        fileName = "yz-rapor.xlsx"; mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    }

    string bodyHtml = $"<div style='font-family:Arial,sans-serif'><p>{System.Net.WebUtility.HtmlEncode(title)}</p>" +
                       $"<p style='color:#555'>{System.Net.WebUtility.HtmlEncode(req.Answer ?? "")}</p>" +
                       "<p style='color:#888;font-size:12px'>Bu e-posta Kooperatif Aidat Takip Sistemi Yapay Zeka Muhasebe Asistanı tarafından gönderilmiştir.</p></div>";

    var sendErr = await Mailer.SendWithAttachment(cfg, req.To!, title, bodyHtml, bytes, fileName, mime);
    if (sendErr != null) return Results.BadRequest(new { error = sendErr });
    return Results.Ok(new { ok = true });
});

// ============ E-POSTA BİLDİRİM EKRANI ============

// -- Mail şablonları: liste --
app.MapGet("/api/mail-templates", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,name,subject,body,attach_statement FROM mail_templates ORDER BY name";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), name = r.GetString(1), subject = r.GetString(2), body = r.GetString(3), attachStatement = r.GetInt64(4) == 1 });
    return Results.Ok(list);
});

// -- Mail şablonu: oluştur --
app.MapPost("/api/mail-templates", (HttpContext ctx, MailTemplateReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Şablon adı zorunludur." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    string now = DateTime.UtcNow.ToString("o");
    cmd.CommandText = "INSERT INTO mail_templates(name,subject,body,attach_statement,created_at,updated_at) VALUES($n,$s,$b,$a,$c,$c)";
    cmd.Parameters.AddWithValue("$n", req.Name);
    cmd.Parameters.AddWithValue("$s", (object?)req.Subject ?? "");
    cmd.Parameters.AddWithValue("$b", (object?)req.Body ?? "");
    cmd.Parameters.AddWithValue("$a", req.AttachStatement ? 1 : 0);
    cmd.Parameters.AddWithValue("$c", now);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true, id = Convert.ToInt64(Db.Scalar(con, "SELECT last_insert_rowid()")) });
});

// -- Mail şablonu: güncelle --
app.MapPut("/api/mail-templates/{id:long}", (HttpContext ctx, long id, MailTemplateReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Şablon adı zorunludur." });
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE mail_templates SET name=$n, subject=$s, body=$b, attach_statement=$a, updated_at=$u WHERE id=$id";
    cmd.Parameters.AddWithValue("$n", req.Name);
    cmd.Parameters.AddWithValue("$s", (object?)req.Subject ?? "");
    cmd.Parameters.AddWithValue("$b", (object?)req.Body ?? "");
    cmd.Parameters.AddWithValue("$a", req.AttachStatement ? 1 : 0);
    cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Mail şablonu: sil --
app.MapDelete("/api/mail-templates/{id:long}", (HttpContext ctx, long id) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "DELETE FROM mail_templates WHERE id=$id";
    cmd.Parameters.AddWithValue("$id", id);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- E-postası tanımlı üyeler (toplu mail gönderim listesi) --
app.MapGet("/api/members-with-email", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT id,kod,name,email FROM users WHERE is_admin=0 AND email IS NOT NULL AND TRIM(email)<>'' ORDER BY name";
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), kod = r.IsDBNull(1) ? "" : r.GetString(1), name = r.GetString(2), email = r.GetString(3) });
    return Results.Ok(list);
});

// -- Toplu mail gönderimi (seçilen şablon + seçilen üyeler) --
app.MapPost("/api/mail/bulk-send", async (HttpContext ctx, BulkMailReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.UserIds == null || req.UserIds.Count == 0) return Results.BadRequest(new { error = "En az bir üye seçmelisiniz." });
    if (req.TemplateId == null) return Results.BadRequest(new { error = "Bir mail şablonu seçmelisiniz." });

    using var con = Db.Open();
    string subject = "", body = ""; bool attachStatement = false;
    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "SELECT subject,body,attach_statement FROM mail_templates WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", req.TemplateId.Value);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return Results.BadRequest(new { error = "Şablon bulunamadı." });
        subject = r.GetString(0); body = r.GetString(1); attachStatement = r.GetInt64(2) == 1;
    }

    var (cfg, _, _) = Program.ReadMailSettings(con);
    var (sent, skipped, errors) = await Mailer.SendBulkTemplate(con, Ledger.LoadPeriods(con), cfg, req.UserIds, subject, body, attachStatement);
    return Results.Ok(new { sent, skipped, errors });
});

// -- Makbuz e-posta şablonu ayarlarını getir --
app.MapGet("/api/receipt-settings", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT mail_subject, mail_body FROM receipt_settings WHERE id=1";
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.NotFound();
    return Results.Ok(new { mailSubject = r.GetString(0), mailBody = r.GetString(1) });
});

// -- Makbuz e-posta şablonu ayarlarını güncelle --
app.MapPut("/api/receipt-settings", (HttpContext ctx, ReceiptSettingsReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE receipt_settings SET mail_subject=$s, mail_body=$b WHERE id=1";
    cmd.Parameters.AddWithValue("$s", (object?)req.MailSubject ?? "");
    cmd.Parameters.AddWithValue("$b", (object?)req.MailBody ?? "");
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Belirtilen tarih aralığındaki ödemeleri (makbuz no + üye e-postasıyla) listeler --
app.MapGet("/api/receipts", (HttpContext ctx, string from, string to) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (!ValidDate(from) || !ValidDate(to)) return Results.BadRequest(new { error = "Geçersiz tarih aralığı." });
    using var con = Db.Open();
    var list = Receipts.ListByDateRange(con, from, to);
    return Results.Ok(list.Select(r => new
    {
        txId = r.TxId,
        receiptNo = r.ReceiptNo,
        date = r.Date,
        amount = r.Amount,
        type = r.Type,
        desc = r.Desc,
        userId = r.UserId,
        userKod = r.UserKod,
        userName = r.UserName,
        userEmail = r.UserEmail
    }));
});

// -- Bir ödeme hareketine ait dijital makbuz PDF'i (admin veya işlemin sahibi üye) --
app.MapGet("/api/receipts/by-tx/{txId:long}/pdf", (HttpContext ctx, long txId) =>
{
    var p = Who(ctx); if (p == null) return Results.Unauthorized();
    using var con = Db.Open();
    if (!p.IsAdmin)
    {
        var ownerId = Db.Scalar(con, $"SELECT user_id FROM transactions WHERE id={txId}");
        if (ownerId == null || Convert.ToInt64(ownerId) != p.UserId)
            return Results.Json(new { error = "Yetkisiz." }, statusCode: 403);
    }
    var bytes = Receipts.GeneratePdf(con, txId, Ledger.LoadPeriods(con));
    if (bytes == null) return Results.NotFound(new { error = "Makbuz bulunamadı." });
    return Results.File(bytes, "application/pdf", "makbuz.pdf");
});

// -- Toplu makbuz e-postası gönderimi (tarih aralığındaki ödemeler, satır başına e-posta) --
app.MapPost("/api/receipts/bulk-email", async (HttpContext ctx, BulkReceiptMailReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (req.Items == null || req.Items.Count == 0) return Results.BadRequest(new { error = "Gönderilecek makbuz bulunamadı." });

    using var con = Db.Open();
    var (cfg, _, _) = Program.ReadMailSettings(con);
    var items = req.Items.Select(i => (i.TxId, i.Email ?? "")).ToList();
    var (sent, skipped, errors) = await Mailer.SendReceiptBulk(con, Ledger.LoadPeriods(con), cfg, items, req.Subject ?? "", req.Body ?? "");
    return Results.Ok(new { sent, skipped, errors });
});

// ============ YEDEKLEME ============
string DbPath() => Path.Combine(app.Environment.ContentRootPath, "koop.db");
string BackupsDir() => Path.Combine(app.Environment.ContentRootPath, "backups");
string? _pendingDriveState = null;

// -- Yedekleme zamanlama ayarlarını getir --
app.MapGet("/api/backup-settings", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"SELECT schedule_enabled,schedule_frequency,schedule_day_of_week,schedule_hour,
                        schedule_minute,destination_local,destination_drive,last_run_at,last_run_status FROM backup_settings WHERE id=1";
    using var r = cmd.ExecuteReader();
    if (!r.Read()) return Results.NotFound();
    return Results.Ok(new
    {
        scheduleEnabled = r.GetInt64(0) == 1,
        scheduleFrequency = r.GetString(1),
        scheduleDayOfWeek = r.GetInt64(2),
        scheduleHour = r.GetInt64(3),
        scheduleMinute = r.GetInt64(4),
        destinationLocal = r.GetInt64(5) == 1,
        destinationDrive = r.GetInt64(6) == 1,
        lastRunAt = r.IsDBNull(7) ? null : r.GetString(7),
        lastRunStatus = r.IsDBNull(8) ? null : r.GetString(8)
    });
});

// -- Yedekleme zamanlama ayarlarını güncelle --
app.MapPut("/api/backup-settings", (HttpContext ctx, BackupSettingsReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = @"UPDATE backup_settings SET schedule_enabled=$e, schedule_frequency=$f, schedule_day_of_week=$d,
                        schedule_hour=$h, schedule_minute=$m, destination_local=$l, destination_drive=$g WHERE id=1";
    cmd.Parameters.AddWithValue("$e", req.ScheduleEnabled ? 1 : 0);
    cmd.Parameters.AddWithValue("$f", req.ScheduleFrequency == "weekly" ? "weekly" : "daily");
    cmd.Parameters.AddWithValue("$d", req.ScheduleDayOfWeek);
    cmd.Parameters.AddWithValue("$h", req.ScheduleHour);
    cmd.Parameters.AddWithValue("$m", req.ScheduleMinute);
    cmd.Parameters.AddWithValue("$l", req.DestinationLocal ? 1 : 0);
    cmd.Parameters.AddWithValue("$g", req.DestinationDrive ? 1 : 0);
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Google Drive ayarlarını getir --
app.MapGet("/api/google-drive-settings", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var cfg = GoogleDrive.ReadConfig(con);
    return Results.Ok(new { clientId = cfg.ClientId, clientSecret = cfg.ClientSecret, connected = GoogleDrive.IsConnected(cfg), connectedEmail = cfg.ConnectedEmail });
});

// -- Google Drive Client ID / Secret kaydet --
app.MapPut("/api/google-drive-settings", (HttpContext ctx, GoogleDriveSettingsReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE google_drive_settings SET client_id=$c, client_secret=$s WHERE id=1";
    cmd.Parameters.AddWithValue("$c", (object?)req.ClientId ?? "");
    cmd.Parameters.AddWithValue("$s", (object?)req.ClientSecret ?? "");
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Google Drive bağlantısını kaldır --
app.MapPost("/api/google-drive/disconnect", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    using var cmd = con.CreateCommand();
    cmd.CommandText = "UPDATE google_drive_settings SET refresh_token='', connected_email='', folder_id='' WHERE id=1";
    cmd.ExecuteNonQuery();
    return Results.Ok(new { ok = true });
});

// -- Google OAuth onay ekranına yönlendirme adresini üretir --
app.MapGet("/api/google-drive/auth-url", (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var cfg = GoogleDrive.ReadConfig(con);
    if (string.IsNullOrWhiteSpace(cfg.ClientId)) return Results.BadRequest(new { error = "Önce Client ID / Client Secret girip kaydedin." });

    string redirectUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}/api/google-drive/callback";
    string state = Guid.NewGuid().ToString("N");
    _pendingDriveState = state;
    string url = GoogleDrive.BuildAuthUrl(cfg.ClientId, redirectUri, state);
    return Results.Ok(new { url, redirectUri });
});

// -- Google OAuth geri çağrısı (Google tarafından yönlendirilir; kimlik doğrulaması yoktur, state ile korunur) --
app.MapGet("/api/google-drive/callback", async (HttpContext ctx, string? code, string? state, string? error) =>
{
    if (!string.IsNullOrEmpty(error)) return Results.Content($"<h3>Google bağlantısı reddedildi: {System.Net.WebUtility.HtmlEncode(error)}</h3><p>Bu sekmeyi kapatabilirsiniz.</p>", "text/html");
    if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state) || state != _pendingDriveState)
        return Results.Content("<h3>Geçersiz veya süresi dolmuş bağlantı isteği.</h3><p>Lütfen Parametreler ekranından tekrar deneyin.</p>", "text/html");
    _pendingDriveState = null;

    using var con = Db.Open();
    var cfg = GoogleDrive.ReadConfig(con);
    string redirectUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}/api/google-drive/callback";
    var (refreshToken, email, err) = await GoogleDrive.ExchangeCodeAsync(cfg.ClientId, cfg.ClientSecret, code, redirectUri);
    if (err != null) return Results.Content($"<h3>Bağlantı başarısız</h3><p>{System.Net.WebUtility.HtmlEncode(err)}</p>", "text/html");

    using (var cmd = con.CreateCommand())
    {
        cmd.CommandText = "UPDATE google_drive_settings SET refresh_token=$r, connected_email=$e WHERE id=1";
        cmd.Parameters.AddWithValue("$r", refreshToken ?? "");
        cmd.Parameters.AddWithValue("$e", email ?? "");
        cmd.ExecuteNonQuery();
    }
    return Results.Content($"<h3>✅ Google Drive bağlandı ({System.Net.WebUtility.HtmlEncode(email ?? "")})</h3><p>Bu sekmeyi kapatıp uygulamaya dönebilirsiniz.</p>", "text/html");
});

// -- Manuel yedekleme (yerel ve/veya Drive) --
app.MapPost("/api/backup/create", async (HttpContext ctx, BackupCreateReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    try
    {
        var status = await BackupService.RunBackup(con, req.Local, req.Drive);
        return Results.Ok(new { ok = true, status });
    }
    catch (Exception ex) { return Results.BadRequest(new { error = "Yedekleme başarısız: " + ex.Message }); }
});

// -- Yedek listesi (yerel + varsa Drive) --
app.MapGet("/api/backup/list", async (HttpContext ctx) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    using var con = Db.Open();
    var local = Backup.ListLocalBackups(BackupsDir())
        .Select(f => new { name = f.Name, sizeBytes = f.SizeBytes, createdAt = f.CreatedAt.ToString("o") }).ToList();

    var cfg = GoogleDrive.ReadConfig(con);
    object? drive = null;
    if (GoogleDrive.IsConnected(cfg))
    {
        var (files, derr) = await GoogleDrive.ListFilesAsync(cfg);
        drive = derr != null
            ? new { error = derr }
            : (object)files!.Select(f => new { id = f.Id, name = f.Name, sizeBytes = f.SizeBytes, createdAt = f.CreatedAt }).ToList();
    }
    return Results.Ok(new { local, drive, driveConnected = GoogleDrive.IsConnected(cfg) });
});

// -- Yerel yedek dosyasını indir --
app.MapGet("/api/backup/download/{fileName}", (HttpContext ctx, string fileName) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (fileName.Contains("..") || Path.IsPathRooted(fileName)) return Results.BadRequest(new { error = "Geçersiz dosya adı." });
    var path = Path.Combine(BackupsDir(), fileName);
    if (!System.IO.File.Exists(path)) return Results.NotFound(new { error = "Yedek bulunamadı." });
    return Results.File(path, "application/octet-stream", fileName);
});

// -- Yerel bir yedekten geri yükle --
app.MapPost("/api/backup/restore-local", (HttpContext ctx, BackupRestoreReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.FileName) || req.FileName.Contains("..") || Path.IsPathRooted(req.FileName))
        return Results.BadRequest(new { error = "Geçersiz dosya adı." });
    var path = Path.Combine(BackupsDir(), req.FileName);
    if (!System.IO.File.Exists(path)) return Results.NotFound(new { error = "Yedek bulunamadı." });
    try
    {
        var safetyFile = Backup.RestoreFromFile(path, DbPath(), BackupsDir());
        Db.Init(DbPath());
        return Results.Ok(new { ok = true, safetyBackup = safetyFile });
    }
    catch (Exception ex) { return Results.BadRequest(new { error = "Geri yükleme başarısız: " + ex.Message }); }
});

// -- Bilgisayardan yüklenen bir dosyadan geri yükle --
app.MapPost("/api/backup/restore-upload", async (HttpContext ctx, IFormFile file) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "Dosya seçilmedi." });

    string tempPath = Path.Combine(Path.GetTempPath(), $"koop-restore-upload-{Guid.NewGuid():N}.db");
    try
    {
        using (var fs = System.IO.File.Create(tempPath)) await file.CopyToAsync(fs);
        var safetyFile = Backup.RestoreFromFile(tempPath, DbPath(), BackupsDir());
        Db.Init(DbPath());
        return Results.Ok(new { ok = true, safetyBackup = safetyFile });
    }
    catch (Exception ex) { return Results.BadRequest(new { error = "Geri yükleme başarısız: " + ex.Message }); }
    finally { try { System.IO.File.Delete(tempPath); } catch { } }
}).DisableAntiforgery();

// -- Google Drive'daki bir yedekten geri yükle --
app.MapPost("/api/backup/restore-drive", async (HttpContext ctx, BackupRestoreDriveReq req) =>
{
    var err = RequireAdmin(ctx, out _); if (err != null) return err;
    if (string.IsNullOrWhiteSpace(req.FileId)) return Results.BadRequest(new { error = "Dosya belirtilmedi." });
    using var con = Db.Open();
    var cfg = GoogleDrive.ReadConfig(con);
    var (bytes, derr) = await GoogleDrive.DownloadFileAsync(cfg, req.FileId);
    if (bytes == null) return Results.BadRequest(new { error = derr });

    string tempPath = Path.Combine(Path.GetTempPath(), $"koop-restore-drive-{Guid.NewGuid():N}.db");
    try
    {
        await System.IO.File.WriteAllBytesAsync(tempPath, bytes);
        var safetyFile = Backup.RestoreFromFile(tempPath, DbPath(), BackupsDir());
        Db.Init(DbPath());
        return Results.Ok(new { ok = true, safetyBackup = safetyFile });
    }
    catch (Exception ex) { return Results.BadRequest(new { error = "Geri yükleme başarısız: " + ex.Message }); }
    finally { try { System.IO.File.Delete(tempPath); } catch { } }
});

app.MapFallbackToFile("index.html");
app.Run();


// ============ DTO'lar ve yardımcılar ============
public record LoginReq(string? Username, string? Password);
public record UserReq(string? Kod, string? Name, string? Username, string? Password, string? Email, bool IsAdmin, string? Phone, string? Address);
public record MeContactReq(string? Email, string? Phone, string? Address);
public record TxReq(long UserId, string? Kind, string? Date, double Amount, string? Type, string? Description);
public record BulkReq(string? Date, double Amount, string? Type, string? Description);
public record ParamRateReq(string? StartDate, string? EndDate, double Rate);
public record TxTypeReq(string? Name, string? Kind);
public record MailSettingsReq(string? SmtpHost, int SmtpPort, string? SmtpUser, string? SmtpPassword,
    string? SmtpFrom, string? SmtpFromName, bool SmtpUseStartTls, string? ReminderSubject, string? ReminderBody);
public record AiSettingsReq(string? ApiKey, string? Model);
public record AiAskReq(string? Question);
public record AiReportReq(string? Title, string? Answer, List<string>? Columns, List<Dictionary<string, JsonElement>>? Rows);
public record AiEmailReq(string? To, string? Format, string? Title, string? Answer, List<string>? Columns, List<Dictionary<string, JsonElement>>? Rows);
public record MailTemplateReq(string? Name, string? Subject, string? Body, bool AttachStatement);
public record BulkMailReq(List<long>? UserIds, long? TemplateId);
public record ReceiptSettingsReq(string? MailSubject, string? MailBody);
public record BulkReceiptMailItem(long TxId, string? Email);
public record BulkReceiptMailReq(List<BulkReceiptMailItem>? Items, string? Subject, string? Body);
public record BackupSettingsReq(bool ScheduleEnabled, string? ScheduleFrequency, int ScheduleDayOfWeek, int ScheduleHour, int ScheduleMinute, bool DestinationLocal, bool DestinationDrive);
public record GoogleDriveSettingsReq(string? ClientId, string? ClientSecret);
public record BackupCreateReq(bool Local, bool Drive);
public record BackupRestoreReq(string? FileName);
public record BackupRestoreDriveReq(string? FileId);
public record UnitReq(string? BlokDaire, string? RoomCount, double? M2, double? Price2022, long? UserId);
public record ExpenseReq(string? PaymentDate, double PaymentAmount, string? ExpenseDate, string? InvoiceNo, string? Description, double ExpenseAmount);
public record CoopDebtReq(string? Creditor, string? Description, double Amount);
public record FixedAssetReq(string? Name, double Quantity, string? PurchaseDate, double PurchaseAmount, string? Description);
public record BankImportRow(int RowNum, string? DateRaw, string? Description, double? Amount, string? Kod, string? Type);
public record BankImportReq(List<BankImportRow>? Rows);
public record CrmAssigneeReq(string? Name, string? Color, long? UserId);
public record CrmTaskReq(string? Title, string? Description, string? Priority, long? AssigneeId, string? DueDate, string? Status);

public partial class Program
{
    /// <summary>SMTP ve hatırlatma e-posta şablonu ayarlarını veritabanından okur.</summary>
    public static (SmtpConfig Cfg, string Subject, string Body) ReadMailSettings(SqliteConnection con)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"SELECT smtp_host,smtp_port,smtp_user,smtp_password,smtp_from,smtp_from_name,smtp_use_starttls,reminder_subject,reminder_body
                            FROM mail_settings WHERE id=1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (new SmtpConfig("", 587, "", "", "", "Kooperatif", true), "", "");
        var cfg = new SmtpConfig(r.GetString(0), (int)r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt64(6) == 1);
        return (cfg, r.GetString(7), r.GetString(8));
    }
}
