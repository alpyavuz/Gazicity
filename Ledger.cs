using System.Globalization;
using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>Borç/ödeme hareketlerinden yürüyen bakiye ve aylık gecikme faizini hesaplar.</summary>
public static class Ledger
{
    public record Tx(long Id, string Date, string Kind, double Amount, string Type, string Desc);
    public record Row(long? TxId, string Date, string Kind, string Type, string Desc, double Borc, double Odeme, double Faiz, double Bal);
    public record Result(List<Row> Rows, double TBorc, double TOdeme, double TFaiz, double Bal);

    /// <summary>Belirli bir tarih aralığında geçerli faiz oranı tanımı.</summary>
    public record RatePeriod(string Start, string End, double Rate);

    private static int MonthKey(DateTime d) => d.Year * 12 + (d.Month - 1);

    /// <summary>Verilen tarihe denk gelen faiz oranını tanımlar listesinden bulur; yoksa 0 döner.</summary>
    private static double RateForDate(List<RatePeriod> periods, DateTime date)
    {
        string ds = date.ToString("yyyy-MM-dd");
        foreach (var p in periods)
            if (string.CompareOrdinal(ds, p.Start) >= 0 && string.CompareOrdinal(ds, p.End) <= 0)
                return p.Rate;
        return 0;
    }

    public static Result Compute(List<Tx> txs, List<RatePeriod> periods)
    {
        var rows = new List<Row>();
        double bal = 0, principalBal = 0, tBorc = 0, tOdeme = 0, tFaiz = 0;
        if (txs.Count == 0) return new Result(rows, 0, 0, 0, 0);

        txs.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));

        var first = DateTime.ParseExact(txs[0].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var now = DateTime.Now;
        int startM = MonthKey(first), nowM = MonthKey(now), ti = 0;

        for (int m = startM; m <= nowM; m++)
        {
            int year = m / 12, mon0 = m % 12; // ay 0 tabanlı
            while (ti < txs.Count)
            {
                var d = DateTime.ParseExact(txs[ti].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (MonthKey(d) != m) break;
                var t = txs[ti];
                if (t.Kind == "borc") { bal += t.Amount; principalBal += t.Amount; tBorc += t.Amount; }
                else { bal -= t.Amount; principalBal -= t.Amount; tOdeme += t.Amount; }
                rows.Add(new Row(t.Id, t.Date, t.Kind, t.Type ?? "", t.Desc ?? "",
                    t.Kind == "borc" ? t.Amount : 0, t.Kind == "odeme" ? t.Amount : 0, 0, bal));
                ti++;
            }
            // ay sonu faizi: yalnızca tamamlanmış aylar ve ödenmemiş (pozitif) anapara bakiyesi üzerinden
            // (faizin faizi alınmaz: hesaplama bal değil, faiz eklenmeyen principalBal üzerinden yapılır)
            if (principalBal > 0 && m < nowM)
            {
                var last = new DateTime(year, mon0 + 1, 1).AddMonths(1).AddDays(-1);
                double ratePct = RateForDate(periods, last);
                if (ratePct > 0)
                {
                    double f = Math.Round(principalBal * (ratePct / 100.0), 2);
                    bal += f; tFaiz += f;
                    rows.Add(new Row(null, last.ToString("yyyy-MM-dd"), "faiz",
                        $"Gecikme Faizi %{ratePct.ToString(CultureInfo.InvariantCulture)}",
                        "Ay sonu bakiye faizi", 0, 0, f, bal));
                }
            }
        }
        return new Result(rows, tBorc, tOdeme, tFaiz, bal);
    }

    /// <summary>Bir üyenin veritabanındaki hareketlerini çekip hesaplar.</summary>
    public static Result ForUser(SqliteConnection con, long userId, List<RatePeriod> periods)
    {
        var txs = new List<Tx>();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT id,date,kind,amount,type,description FROM transactions WHERE user_id=$u ORDER BY date";
        cmd.Parameters.AddWithValue("$u", userId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            txs.Add(new Tx(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDouble(3),
                r.IsDBNull(4) ? "" : r.GetString(4), r.IsDBNull(5) ? "" : r.GetString(5)));
        return Compute(txs, periods);
    }

    /// <summary>Parametreler sayfasında tanımlanan faiz oranı aralıklarını yükler.</summary>
    public static List<RatePeriod> LoadPeriods(SqliteConnection con)
    {
        var list = new List<RatePeriod>();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT start_date,end_date,rate FROM params ORDER BY start_date";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new RatePeriod(r.GetString(0), r.GetString(1), r.GetDouble(2)));
        return list;
    }
}
