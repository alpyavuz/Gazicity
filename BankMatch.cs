using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>
/// Banka ekstresi açıklama metninden üye kodu tespiti.
/// Blok/daire numarası ve/veya ödeyen-alıcı adı, gerçek üyeler/daireler tablosuna karşı eşleştirilir.
/// Emin olunamayan (çelişkili, çok anlamlı veya hiç sinyal içermeyen) satırlar boş bırakılır.
/// </summary>
public static class BankMatch
{
    private static readonly (string From, string To) TrMap = ("İIŞşĞğÜüÖöÇç", "IISSGGUUOOCC");

    private static readonly Regex[] BlokPatterns =
    {
        new(@"([A-Z])\s*[-/]?\s*(\d)\s*BLOK\s*(?:KAT[:\s\-]*\d+\s*)?DA[İIA]RE[:\.\s\-]*(\d+)"),
        new(@"([A-Z])\s*(\d)\s*(?:KAT[:\s]*\d+\s*)?DA[İIA]RE[:\.\s\-]*(\d+)"),
        new(@"([A-Z])\s*[-/]?\s*(\d)\s*D[/\.\s]+(\d+)"),
        new(@"([A-Z])(\d)D[:\s]*(\d+)"),
        new(@"\b([A-Z])\s*(\d)\s*D(\d+)\b"),
        new(@"\b([A-Z])\s*(\d)\s+BLOK\s+D(\d+)\b"),
    };

    private static readonly Regex NamePayerRe = new(@"^(.*?)\s*'\s*DAN\b", RegexOptions.IgnoreCase);
    private static readonly Regex NameAdinaRe = new(@"\bADINA\b\s+([A-ZÇĞİÖŞÜa-zçğıöşü ]+?)(?:\s+\d|\s+F\d|\s+C\d|\s+H\d|$)", RegexOptions.IgnoreCase);
    private static readonly Regex NameSlashPrefixRe = new(@"^([A-ZÇĞİÖŞÜ][A-ZÇĞİÖŞÜ ]{3,40}?)\s{2,}/");
    private static readonly Regex NameSlashSuffixRe = new(@"/([A-ZÇĞİÖŞÜ][A-ZÇĞİÖŞÜ]+(?:\s+[A-ZÇĞİÖŞÜ][A-ZÇĞİÖŞÜ]+){1,3})\s");
    private static readonly Regex HasAdinaRe = new(@"\bADINA\b", RegexOptions.IgnoreCase);
    private static readonly Regex NonAlnumSpace = new(@"[^A-Z0-9 ]");
    private static readonly Regex MultiSpace = new(@"\s+");

    public static string Norm(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            int idx = TrMap.From.IndexOf(ch);
            sb.Append(idx >= 0 ? TrMap.To[idx] : ch);
        }
        var up = sb.ToString().Replace('ı', 'I').ToUpperInvariant();
        up = NonAlnumSpace.Replace(up, " ");
        up = MultiSpace.Replace(up, " ").Trim();
        return up;
    }

    public record Lookups(Dictionary<string, string> UniqueNames, Dictionary<string, string> BlokDaireToKod);

    /// <summary>Canlı veritabanından, eşleştirme için gereken isim ve blok/daire sözlüklerini kurar.</summary>
    public static Lookups BuildLookups(SqliteConnection con)
    {
        var nameToKods = new Dictionary<string, List<string>>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT kod,name FROM users WHERE is_admin=0 AND kod IS NOT NULL AND kod<>''";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var kod = r.GetString(0);
                var n = Norm(r.GetString(1));
                if (n.Length == 0) continue;
                if (!nameToKods.TryGetValue(n, out var list)) nameToKods[n] = list = new List<string>();
                list.Add(kod);
            }
        }
        var uniqueNames = nameToKods.Where(kv => kv.Value.Count == 1).ToDictionary(kv => kv.Key, kv => kv.Value[0]);

        var blokToKod = new Dictionary<string, string>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = @"SELECT u.blok_daire, m.kod FROM units u JOIN users m ON m.id=u.user_id WHERE u.user_id IS NOT NULL";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var bd = r.GetString(0).ToUpperInvariant();
                var m = Regex.Match(bd, @"^([A-Z]+\d+)D(\d+)$");
                if (!m.Success) continue;
                var key = $"{m.Groups[1].Value}-{int.Parse(m.Groups[2].Value)}";
                blokToKod[key] = r.GetString(1);
            }
        }
        return new Lookups(uniqueNames, blokToKod);
    }

    private static string? ExtractBlokDaire(string text)
    {
        var t = text.Replace('İ', 'I').Replace('ı', 'I').ToUpperInvariant();
        foreach (var pat in BlokPatterns)
        {
            var m = pat.Match(t);
            if (m.Success)
            {
                var letter = m.Groups[1].Value;
                var num = m.Groups[2].Value;
                var daire = int.Parse(m.Groups[3].Value);
                return $"{letter}{num}-{daire}";
            }
        }
        return null;
    }

    private static List<string> ExtractNames(string text)
    {
        var cands = new List<string>();
        var m = NamePayerRe.Match(text);
        if (m.Success) cands.Add(Norm(m.Groups[1].Value));
        var m2 = NameAdinaRe.Match(text);
        if (m2.Success) cands.Add(Norm(m2.Groups[1].Value));
        var m3 = NameSlashPrefixRe.Match(text);
        if (m3.Success) cands.Add(Norm(m3.Groups[1].Value));
        var m4 = NameSlashSuffixRe.Match(text);
        if (m4.Success) cands.Add(Norm(m4.Groups[1].Value));
        return cands.Where(c => c.Length > 0).ToList();
    }

    public record MatchResult(string? Kod, string Reason);

    /// <summary>Bir satırın açıklama metninden üye kodu tespit etmeye çalışır. Emin olunamayan durumlarda Kod=null döner.</summary>
    public static MatchResult Match(string? aciklama, Lookups lk)
    {
        if (string.IsNullOrWhiteSpace(aciklama)) return new MatchResult(null, "Açıklama boş.");

        var bdKey = ExtractBlokDaire(aciklama);
        string? bdKod = bdKey != null && lk.BlokDaireToKod.TryGetValue(bdKey, out var bk) ? bk : null;

        var nameCands = ExtractNames(aciklama);
        var nameKods = new HashSet<string>();
        foreach (var nc in nameCands)
            if (lk.UniqueNames.TryGetValue(nc, out var nk)) nameKods.Add(nk);

        bool hasAdina = HasAdinaRe.IsMatch(aciklama);

        if (bdKod != null && nameKods.Count > 0)
        {
            if (nameKods.Contains(bdKod))
                return new MatchResult(bdKod, $"Blok/daire ve ad uyumlu (blok={bdKey}).");
            if (hasAdina)
                return new MatchResult(bdKod, $"\"ADINA\" ifadesi var, blok/daire esas alındı (blok={bdKey}).");
            return new MatchResult(null, $"Çelişki: blok/daire {bdKey} → {bdKod}, isim → {string.Join(",", nameKods)}.");
        }
        if (bdKod != null)
            return new MatchResult(bdKod, $"Blok/daire eşleşti ({bdKey}).");
        if (nameKods.Count == 1)
            return new MatchResult(nameKods.First(), $"Tek isim eşleşmesi ({string.Join(", ", nameCands)}).");
        if (nameKods.Count > 1)
            return new MatchResult(null, $"Birden fazla isim adayı eşleşti: {string.Join(", ", nameKods)}.");
        return new MatchResult(null, "Açıklamada blok/daire veya tanınan bir isim bulunamadı.");
    }
}
