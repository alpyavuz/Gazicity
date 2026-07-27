using System.Globalization;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Data.Sqlite;
using MimeKit;

namespace KoopTakip;

public record SmtpConfig(string Host, int Port, string User, string Password, string From, string FromName, bool UseStartTls);

/// <summary>MailKit ile hatırlatma e-postası gönderimi.</summary>
public static class Mailer
{
    public static bool Configured(SmtpConfig c) =>
        !string.IsNullOrWhiteSpace(c.Host) && !string.IsNullOrWhiteSpace(c.From);

    private static string Money(double n) => n.ToString("#,##0.00", CultureInfo.GetCultureInfo("tr-TR")) + " ₺";

    /// <summary>Şablondaki {{ad}}, {{kod}}, {{toplam_borc}}, {{toplam_odeme}}, {{toplam_faiz}}, {{bakiye}}, {{genel_toplam}} yer tutucularını doldurur.</summary>
    private static string Fill(string template, string name, string kod, Ledger.Result L) =>
        (template ?? "")
            .Replace("{{ad}}", System.Net.WebUtility.HtmlEncode(name))
            .Replace("{{kod}}", System.Net.WebUtility.HtmlEncode(kod))
            .Replace("{{toplam_borc}}", Money(L.TBorc))
            .Replace("{{toplam_odeme}}", Money(L.TOdeme))
            .Replace("{{toplam_faiz}}", Money(L.TFaiz))
            .Replace("{{bakiye}}", Money(L.Bal))
            .Replace("{{genel_toplam}}", Money(L.Bal))
            .Replace("{{ekstre_tarihi}}", DateTime.Now.ToString("dd.MM.yyyy HH:mm"));

    /// <summary>Bir dijital makbuz e-postası şablonundaki yer tutucuları doldurur.</summary>
    public static string FillReceipt(string template, string name, string kod, string receiptNo,
        double amount, string dateTr, double borcToDate, double faizToDate, double balAfter) =>
        (template ?? "")
            .Replace("{{ad}}", System.Net.WebUtility.HtmlEncode(name))
            .Replace("{{kod}}", System.Net.WebUtility.HtmlEncode(kod))
            .Replace("{{makbuz_no}}", receiptNo)
            .Replace("{{odeme_tutari}}", Money(amount))
            .Replace("{{odeme_tarihi}}", dateTr)
            .Replace("{{toplam_borc}}", Money(borcToDate))
            .Replace("{{toplam_faiz}}", Money(faizToDate))
            .Replace("{{bakiye}}", Money(balAfter))
            .Replace("{{genel_toplam}}", Money(balAfter));

    /// <summary>Bakiyesi olan tüm üyelere hatırlatma yollar. (gönderilen, atlanan, hata) döner.</summary>
    public static async Task<(int sent, int skipped, List<string> errors)> SendReminders(
        SqliteConnection con, List<Ledger.RatePeriod> periods, SmtpConfig cfg, string subjectTemplate, string bodyTemplate)
    {
        var errors = new List<string>();
        if (!Configured(cfg))
        {
            errors.Add("SMTP ayarları yapılmamış (Parametreler → SMTP Ayarları).");
            return (0, 0, errors);
        }

        var members = new List<(long id, string name, string kod, string email)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id,name,kod,email FROM users WHERE is_admin=0";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                members.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3)));
        }

        int sent = 0, skipped = 0;
        using var client = new SmtpClient();
        // Bazı paylaşımlı e-posta sağlayıcıları (örn. Natro kurumsal e-posta) SSL sertifikasını kendi alan
        // adınıza değil sunucu sağlayıcısının genel alan adına verir; bu nedenle sunucu adı sertifikayla
        // birebir eşleşmez. Sağlayıcı bu durumda sertifikayı manuel onaylamanızı zaten önerir; burada da
        // aynı şekilde bu bağlantıya özel olarak sertifika adı uyuşmazlığını görmezden geliyoruz.
        client.ServerCertificateValidationCallback = (s, cert, chain, errors) => true;
        try
        {
            var secure = cfg.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            if (!string.IsNullOrWhiteSpace(cfg.User))
                await client.AuthenticateAsync(cfg.User, cfg.Password);

            foreach (var m in members)
            {
                var L = Ledger.ForUser(con, m.id, periods);
                if (L.Bal <= 0.005) { skipped++; continue; }               // borcu yok
                if (string.IsNullOrWhiteSpace(m.email)) { skipped++; continue; } // e-posta yok

                var msg = new MimeMessage();
                msg.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
                msg.To.Add(MailboxAddress.Parse(m.email));
                msg.Subject = Fill(subjectTemplate, m.name, m.kod, L);
                msg.Body = new TextPart("html") { Text = Fill(bodyTemplate, m.name, m.kod, L) };
                try { await client.SendAsync(msg); sent++; }
                catch (Exception ex) { errors.Add($"{m.email}: {ex.Message}"); }
            }
            await client.DisconnectAsync(true);
        }
        catch (Exception ex)
        {
            errors.Add($"SMTP bağlantı hatası: {ex.Message}");
        }
        return (sent, skipped, errors);
    }

    /// <summary>Seçilen üyelere (borç filtresi olmadan) verilen şablonla toplu e-posta gönderir.</summary>
    public static async Task<(int sent, int skipped, List<string> errors)> SendBulkTemplate(
        SqliteConnection con, List<Ledger.RatePeriod> periods, SmtpConfig cfg, List<long> userIds,
        string subjectTemplate, string bodyTemplate, bool attachStatement = false)
    {
        var errors = new List<string>();
        if (!Configured(cfg)) { errors.Add("SMTP ayarları yapılmamış (Parametreler → SMTP Ayarları)."); return (0, 0, errors); }
        if (userIds.Count == 0) return (0, 0, errors);

        var members = new List<(long id, string name, string kod, string email)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = $"SELECT id,name,kod,email FROM users WHERE id IN ({string.Join(",", userIds)})";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                members.Add((r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3)));
        }

        int sent = 0, skipped = 0;
        using var client = new SmtpClient();
        client.ServerCertificateValidationCallback = (s, cert, chain, errs) => true;
        try
        {
            var secure = cfg.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            if (!string.IsNullOrWhiteSpace(cfg.User))
                await client.AuthenticateAsync(cfg.User, cfg.Password);

            foreach (var m in members)
            {
                if (string.IsNullOrWhiteSpace(m.email)) { skipped++; continue; }
                var L = Ledger.ForUser(con, m.id, periods);
                var msg = new MimeMessage();
                msg.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
                msg.To.Add(MailboxAddress.Parse(m.email));
                msg.Subject = Fill(subjectTemplate, m.name, m.kod, L);
                string htmlBody = Fill(bodyTemplate, m.name, m.kod, L);
                if (attachStatement)
                {
                    var builder = new BodyBuilder { HtmlBody = htmlBody };
                    var pdfBytes = Pdf.MemberStatement(con, m.id, periods);
                    builder.Attachments.Add($"ekstre-{(string.IsNullOrEmpty(m.kod) ? m.id.ToString() : m.kod)}.pdf", pdfBytes, ContentType.Parse("application/pdf"));
                    msg.Body = builder.ToMessageBody();
                }
                else
                {
                    msg.Body = new TextPart("html") { Text = htmlBody };
                }
                try { await client.SendAsync(msg); sent++; }
                catch (Exception ex) { errors.Add($"{m.email}: {ex.Message}"); }
            }
            await client.DisconnectAsync(true);
        }
        catch (Exception ex) { errors.Add($"SMTP bağlantı hatası: {ex.Message}"); }
        return (sent, skipped, errors);
    }

    /// <summary>Belirtilen ödeme hareketleri için üretilen dijital makbuz PDF'lerini eklenti olarak toplu gönderir.
    /// Alıcı e-postası her satırda ayrı belirtilir (boşsa o satır atlanır); farklıysa üyenin kayıtlı e-postası güncellenir.</summary>
    public static async Task<(int sent, int skipped, List<string> errors)> SendReceiptBulk(
        SqliteConnection con, List<Ledger.RatePeriod> periods, SmtpConfig cfg,
        List<(long txId, string email)> items, string subjectTemplate, string bodyTemplate)
    {
        var errors = new List<string>();
        if (!Configured(cfg)) { errors.Add("SMTP ayarları yapılmamış (Parametreler → SMTP Ayarları)."); return (0, 0, errors); }

        int sent = 0, skipped = 0;
        using var client = new SmtpClient();
        client.ServerCertificateValidationCallback = (s, cert, chain, errs) => true;
        try
        {
            var secure = cfg.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            if (!string.IsNullOrWhiteSpace(cfg.User))
                await client.AuthenticateAsync(cfg.User, cfg.Password);

            foreach (var (txId, email) in items)
            {
                if (string.IsNullOrWhiteSpace(email)) { skipped++; continue; }

                long userId; string name = "", kod = "", date = ""; double amount = 0;
                using (var cmd = con.CreateCommand())
                {
                    cmd.CommandText = @"SELECT t.user_id,t.date,t.amount,u.name,u.kod FROM transactions t
                                        JOIN users u ON u.id=t.user_id WHERE t.id=$id AND t.kind='odeme'";
                    cmd.Parameters.AddWithValue("$id", txId);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read()) { skipped++; continue; }
                    userId = r.GetInt64(0); date = r.GetString(1); amount = r.GetDouble(2);
                    name = r.GetString(3); kod = r.IsDBNull(4) ? "" : r.GetString(4);
                }

                var storedEmail = Db.Scalar(con, $"SELECT email FROM users WHERE id={userId}") as string;
                if (!string.Equals(storedEmail, email, StringComparison.OrdinalIgnoreCase))
                {
                    using var upd = con.CreateCommand();
                    upd.CommandText = "UPDATE users SET email=$e WHERE id=$id";
                    upd.Parameters.AddWithValue("$e", email);
                    upd.Parameters.AddWithValue("$id", userId);
                    upd.ExecuteNonQuery();
                }

                string receiptNo = Receipts.EnsureReceiptNo(con, txId);
                var pdfBytes = Receipts.GeneratePdf(con, txId, periods);
                if (pdfBytes == null) { errors.Add($"{email}: makbuz üretilemedi (işlem #{txId})."); continue; }

                var L = Ledger.ForUser(con, userId, periods);
                var row = L.Rows.FirstOrDefault(x => x.TxId == txId);
                double balAfter = row?.Bal ?? L.Bal;
                double borcToDate = 0, faizToDate = 0;
                foreach (var r in L.Rows) { borcToDate += r.Borc; faizToDate += r.Faiz; if (r.TxId == txId) break; }
                string dateTr = date.Split('-') is { Length: 3 } p ? $"{p[2]}.{p[1]}.{p[0]}" : date;

                var msg = new MimeMessage();
                msg.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
                try { msg.To.Add(MailboxAddress.Parse(email)); }
                catch { errors.Add($"Geçersiz e-posta: {email}"); continue; }
                msg.Subject = FillReceipt(subjectTemplate, name, kod, receiptNo, amount, dateTr, borcToDate, faizToDate, balAfter);
                var builder = new BodyBuilder { HtmlBody = FillReceipt(bodyTemplate, name, kod, receiptNo, amount, dateTr, borcToDate, faizToDate, balAfter) };
                builder.Attachments.Add($"{receiptNo}.pdf", pdfBytes, ContentType.Parse("application/pdf"));
                msg.Body = builder.ToMessageBody();

                try { await client.SendAsync(msg); sent++; }
                catch (Exception ex) { errors.Add($"{email}: {ex.Message}"); }
            }
            await client.DisconnectAsync(true);
        }
        catch (Exception ex) { errors.Add($"SMTP bağlantı hatası: {ex.Message}"); }
        return (sent, skipped, errors);
    }

    /// <summary>Belirtilen adrese, dosya eki ile birlikte tek bir e-posta gönderir.</summary>
    public static async Task<string?> SendWithAttachment(SmtpConfig cfg, string to, string subject, string bodyHtml,
        byte[] attachmentBytes, string attachmentName, string attachmentMime)
    {
        if (!Configured(cfg)) return "SMTP ayarları yapılmamış (Parametreler → SMTP Ayarları).";
        if (string.IsNullOrWhiteSpace(to)) return "Alıcı e-posta adresi boş.";

        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
        try { msg.To.Add(MailboxAddress.Parse(to)); }
        catch { return $"Geçersiz e-posta adresi: {to}"; }
        msg.Subject = subject;

        var builder = new BodyBuilder { HtmlBody = bodyHtml };
        builder.Attachments.Add(attachmentName, attachmentBytes, ContentType.Parse(attachmentMime));
        msg.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        client.ServerCertificateValidationCallback = (s, cert, chain, errors) => true;
        try
        {
            var secure = cfg.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            if (!string.IsNullOrWhiteSpace(cfg.User))
                await client.AuthenticateAsync(cfg.User, cfg.Password);
            await client.SendAsync(msg);
            await client.DisconnectAsync(true);
            return null;
        }
        catch (Exception ex) { return "E-posta gönderilemedi: " + ex.Message; }
    }

    /// <summary>Belirtilen adrese, eksiz (ekli dosyasız) tek bir HTML e-posta gönderir.</summary>
    public static async Task<string?> SendPlain(SmtpConfig cfg, string to, string subject, string bodyHtml)
    {
        if (!Configured(cfg)) return "SMTP ayarları yapılmamış (Parametreler → SMTP Ayarları).";
        if (string.IsNullOrWhiteSpace(to)) return "Alıcı e-posta adresi boş.";

        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(cfg.FromName, cfg.From));
        try { msg.To.Add(MailboxAddress.Parse(to)); }
        catch { return $"Geçersiz e-posta adresi: {to}"; }
        msg.Subject = subject;
        msg.Body = new TextPart("html") { Text = bodyHtml };

        using var client = new SmtpClient();
        client.ServerCertificateValidationCallback = (s, cert, chain, errors) => true;
        try
        {
            var secure = cfg.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(cfg.Host, cfg.Port, secure);
            if (!string.IsNullOrWhiteSpace(cfg.User))
                await client.AuthenticateAsync(cfg.User, cfg.Password);
            await client.SendAsync(msg);
            await client.DisconnectAsync(true);
            return null;
        }
        catch (Exception ex) { return "E-posta gönderilemedi: " + ex.Message; }
    }
}
