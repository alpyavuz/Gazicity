namespace KoopTakip;

/// <summary>Zamanı gelen (tarihi bugüne ulaşmış) zamanlanmış toplu borçlandırma kayıtlarını
/// otomatik olarak tüm üyelere işler ve işlenen kaydı listeden kaldırır.</summary>
public class ScheduledBulkDebtService : BackgroundService
{
    private readonly ILogger<ScheduledBulkDebtService> _log;

    public ScheduledBulkDebtService(ILogger<ScheduledBulkDebtService> log) => _log = log;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Tick(); }
            catch (Exception ex) { _log.LogError(ex, "Zamanlanmış toplu borçlandırma görevi hatası"); }
            await Task.Delay(TimeSpan.FromMinutes(30), ct);
        }
    }

    private void Tick()
    {
        using var con = Db.Open();
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        var due = new List<(long id, string date, double amount, string type, string desc)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id,date,amount,type,description FROM scheduled_bulk_debts WHERE date<=$t";
            cmd.Parameters.AddWithValue("$t", today);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                due.Add((r.GetInt64(0), r.GetString(1), r.GetDouble(2),
                    r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4)));
        }
        if (due.Count == 0) return;

        foreach (var item in due)
        {
            int count = BulkDebt.ApplyToAllMembers(con, item.date, item.amount, item.type, item.desc);
            using var del = con.CreateCommand();
            del.CommandText = "DELETE FROM scheduled_bulk_debts WHERE id=$id";
            del.Parameters.AddWithValue("$id", item.id);
            del.ExecuteNonQuery();
            _log.LogInformation("Zamanlanmış toplu borçlandırma işlendi: {Date} / {Amount} ({Count} üye)", item.date, item.amount, count);
        }
    }
}
