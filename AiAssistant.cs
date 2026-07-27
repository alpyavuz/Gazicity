using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>Anthropic API ile üye/hareket verilerine dayalı doğal dil sorularını cevaplayan muhasebe asistanı.</summary>
public static class AiAssistant
{
    public record AskResult(string Answer, string? TableTitle, List<string>? Columns, List<Dictionary<string, object?>>? Rows, string? Error);

    /// <summary>Tüm üyelerin güncel bakiye/faiz durumu ve aylık tahsilat verilerini modele verilecek JSON olarak üretir.</summary>
    public static string BuildContext(SqliteConnection con)
    {
        var periods = Ledger.LoadPeriods(con);
        var today = DateTime.Now;

        var members = new List<(long id, string kod, string name, string email, string phone)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id,kod,name,email,phone FROM users WHERE is_admin=0 ORDER BY kod";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                members.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4)));
        }

        var lastPay = new Dictionary<long, string>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT user_id, MAX(date) FROM transactions WHERE kind='odeme' GROUP BY user_id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(1)) lastPay[r.GetInt64(0)] = r.GetString(1);
        }

        var monthKeys = new List<string>();
        for (int i = 2; i >= 0; i--) monthKeys.Add(today.AddMonths(-i).ToString("yyyy-MM"));

        var memberMonthly = new Dictionary<(long, string), double>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT user_id, strftime('%Y-%m',date) ym, SUM(amount) FROM transactions WHERE kind='odeme' GROUP BY user_id, ym";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                memberMonthly[(r.GetInt64(0), r.GetString(1))] = r.GetDouble(2);
        }

        var globalMonthly = new List<object>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = @"SELECT strftime('%Y-%m',date) ym, SUM(amount) FROM transactions
                                 WHERE kind='odeme' AND date >= $from GROUP BY ym ORDER BY ym";
            cmd.Parameters.AddWithValue("$from", today.AddMonths(-12).ToString("yyyy-MM-01"));
            using var r = cmd.ExecuteReader();
            while (r.Read()) globalMonthly.Add(new { ay = r.GetString(0), toplamOdeme = Math.Round(r.GetDouble(1), 2) });
        }

        var memberList = new List<object>();
        foreach (var m in members)
        {
            var L = Ledger.ForUser(con, m.id, periods);
            var son3Ay = monthKeys.Select(mk => new { ay = mk, odeme = Math.Round(memberMonthly.TryGetValue((m.id, mk), out var v) ? v : 0.0, 2) }).ToList();
            memberList.Add(new
            {
                kod = m.kod,
                ad = m.name,
                email = m.email,
                telefon = m.phone,
                toplamBorc = Math.Round(L.TBorc, 2),
                toplamOdeme = Math.Round(L.TOdeme, 2),
                toplamFaiz = Math.Round(L.TFaiz, 2),
                kalanBakiye = Math.Round(L.Bal, 2),
                sonOdemeTarihi = lastPay.TryGetValue(m.id, out var lp) ? lp : null,
                sonUcAyOdemeleri = son3Ay
            });
        }

        var ctx = new
        {
            bugun = today.ToString("yyyy-MM-dd"),
            toplamUyeSayisi = members.Count,
            aylikTahsilatSon12Ay = globalMonthly,
            uyeler = memberList
        };

        return JsonSerializer.Serialize(ctx, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(150) };

    private const string SystemPrompt = @"Sen bir kooperatif aidat takip sisteminin muhasebe asistanısın. Sana JSON formatında güncel üye ve tahsilat verileri verilecek.
Kurallar:
- SADECE verilen JSON verisindeki bilgilere dayanarak cevap ver. Veride olmayan hiçbir şeyi uydurma; veri yoksa bunu belirt.
- 'güncel borç', 'bakiye', 'kalan borç' sorulduğunda kalanBakiye alanını kullan; 'toplam borç' veya 'tahakkuk' sorulduğunda toplamBorc alanını kullan.
- 'ödeme yapmıyor' / 'ödeme yapmadı' gibi ifadeler için sonUcAyOdemeleri ve sonOdemeTarihi alanlarını kullan.
- Cevabın SADECE aşağıdaki JSON formatında olmalı, başka hiçbir açıklama veya metin ekleme, kod bloğu (```) kullanma:
{""answer"": ""kısa net Türkçe cevap metni"", ""tableTitle"": ""liste/rapor ise kısa başlık, değilse null"", ""columns"": [""Sütun1"",""Sütun2""] veya null, ""rows"": [{""Sütun1"":değer,""Sütun2"":değer}] veya null}
- Soru bir liste/rapor istiyorsa (""listele"", ""raporla"", ""kimler"", ""hangi üyeler"" gibi) columns ve rows doldur; tekil bir değer sorusuysa (örn. tek bir üyenin bakiyesi) columns/rows null bırak, cevabı answer içinde ver.
- Para tutarlarını '#.###,## ₺' formatında Türkçe yaz. Tarihleri gg.aa.yyyy formatında yaz.";

    public static async Task<AskResult> AskAsync(string apiKey, string model, string context, string question)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new AskResult("", null, null, null, "API anahtarı yapılandırılmamış. Parametreler → Yapay Zeka Ayarları bölümünden ekleyin.");

        var body = new
        {
            model = string.IsNullOrWhiteSpace(model) ? "claude-sonnet-5" : model,
            max_tokens = 16000,
            thinking = new { type = "adaptive" },
            output_config = new { effort = "low" },
            system = SystemPrompt,
            messages = new[] { new { role = "user", content = $"GÜNCEL VERİ:\n{context}\n\nSORU: {question}" } }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req); }
        catch (Exception ex) { return new AskResult("", null, null, null, "API bağlantı hatası: " + ex.Message); }

        var respText = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            string apiErr = respText;
            try
            {
                using var errDoc = JsonDocument.Parse(respText);
                if (errDoc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m))
                    apiErr = m.GetString() ?? respText;
            }
            catch { /* ham metni kullan */ }
            return new AskResult("", null, null, null, $"API hatası ({(int)resp.StatusCode}): {apiErr}");
        }

        try
        {
            using var doc = JsonDocument.Parse(respText);
            if (!doc.RootElement.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.Array)
                return new AskResult("", null, null, null, "Yanıt beklenmeyen bir formatta geldi (content alanı yok).");

            // content dizisindeki bloklar 'text' dışında (örn. 'thinking') türde de olabilir; sadece metin bloklarını birleştir.
            var sb = new StringBuilder();
            var blockTypes = new List<string>();
            foreach (var block in contentEl.EnumerateArray())
            {
                string bt = block.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "?") : "?";
                blockTypes.Add(bt);
                if (bt == "text" && block.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                    sb.Append(txt.GetString());
            }
            string textOut = sb.ToString();
            if (string.IsNullOrWhiteSpace(textOut))
            {
                string stopReason = doc.RootElement.TryGetProperty("stop_reason", out var sr) ? (sr.GetString() ?? "?") : "?";
                return new AskResult("", null, null, null,
                    $"Model metin içeren bir yanıt döndürmedi. (blok türleri: {string.Join(",", blockTypes)}; stop_reason: {stopReason})");
            }
            return ParseModelJson(textOut);
        }
        catch (Exception ex)
        {
            string snippet = respText.Length > 300 ? respText[..300] + "…" : respText;
            return new AskResult("", null, null, null, $"Yanıt işlenemedi: {ex.Message}\nHam yanıt: {snippet}");
        }
    }

    private static AskResult ParseModelJson(string text)
    {
        string s = text.Trim();
        if (s.StartsWith("```"))
        {
            int firstNl = s.IndexOf('\n');
            if (firstNl >= 0) s = s[(firstNl + 1)..];
            if (s.EndsWith("```")) s = s[..^3];
            s = s.Trim();
        }
        // Model, talimata rağmen JSON'dan önce/sonra düz metin ekleyebilir; ilk '{' ile son '}' arasındaki
        // bölümü JSON adayı olarak çıkar (dıştaki metin varsa yok say).
        if (!s.StartsWith("{"))
        {
            int firstBrace = s.IndexOf('{');
            int lastBrace = s.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
                s = s[firstBrace..(lastBrace + 1)];
        }
        try
        {
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            string answer = root.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String ? (a.GetString() ?? "") : text;
            string? tableTitle = root.TryGetProperty("tableTitle", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;

            List<string>? columns = null;
            if (root.TryGetProperty("columns", out var colsEl) && colsEl.ValueKind == JsonValueKind.Array)
                columns = colsEl.EnumerateArray().Select(c => c.GetString() ?? "").ToList();

            List<Dictionary<string, object?>>? rows = null;
            if (root.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
            {
                rows = new List<Dictionary<string, object?>>();
                foreach (var rowEl in rowsEl.EnumerateArray())
                {
                    var d = new Dictionary<string, object?>();
                    foreach (var prop in rowEl.EnumerateObject())
                        d[prop.Name] = prop.Value.ValueKind switch
                        {
                            JsonValueKind.Number => prop.Value.GetDouble(),
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            JsonValueKind.Null => null,
                            _ => prop.Value.ToString()
                        };
                    rows.Add(d);
                }
            }
            return new AskResult(answer, tableTitle, columns, rows, null);
        }
        catch
        {
            return new AskResult(text, null, null, null, null);
        }
    }
}
