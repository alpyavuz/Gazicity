using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>Tüm üyelere (yönetici hariç) aynı borç kaydını işleyen paylaşılan mantık.
/// Hem anlık "Tüm Üyelere Borç İşle" işleminde hem de zamanlanmış toplu borçlandırma
/// tarihi geldiğinde arka plan servisi tarafından kullanılır.</summary>
public static class BulkDebt
{
    public static int ApplyToAllMembers(SqliteConnection con, string date, double amount, string? type, string? description)
    {
        var ids = new List<long>();
        using (var q = con.CreateCommand())
        {
            q.CommandText = "SELECT id FROM users WHERE is_admin=0";
            using var r = q.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }
        using var tx = con.BeginTransaction();
        string now = DateTime.UtcNow.ToString("o");
        foreach (var uid in ids)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = @"INSERT INTO transactions(user_id,kind,date,amount,type,description,created_at,source)
                                VALUES($u,'borc',$d,$a,$t,$desc,$c,'bulk')";
            cmd.Parameters.AddWithValue("$u", uid);
            cmd.Parameters.AddWithValue("$d", date);
            cmd.Parameters.AddWithValue("$a", amount);
            cmd.Parameters.AddWithValue("$t", (object?)type ?? "");
            cmd.Parameters.AddWithValue("$desc", (object?)description ?? "");
            cmd.Parameters.AddWithValue("$c", now);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return ids.Count;
    }
}
