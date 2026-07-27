namespace KoopTakip;

/// <summary>Ayda bir (yapılandırılan gün/saatte) otomatik hatırlatma gönderen arka plan görevi.</summary>
public class ReminderService : BackgroundService
{
    private readonly IConfiguration _cfg;
    private readonly ILogger<ReminderService> _log;

    public ReminderService(IConfiguration cfg, ILogger<ReminderService> log)
    {
        _cfg = cfg; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception ex) { _log.LogError(ex, "Hatırlatma görevi hatası"); }
            await Task.Delay(TimeSpan.FromMinutes(30), ct);
        }
    }

    private async Task Tick()
    {
        if (!_cfg.GetValue("Reminders:Enabled", false)) return;

        int day = _cfg.GetValue("Reminders:DayOfMonth", 1);
        int hour = _cfg.GetValue("Reminders:Hour", 9);
        var now = DateTime.Now;
        if (now.Day != day || now.Hour != hour) return;

        using var con = Db.Open();

        // Bu ay zaten gönderildiyse tekrar gönderme
        string monthTag = now.ToString("yyyy-MM");
        string? last;
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT last_reminder FROM reminder_state WHERE id=1";
            last = cmd.ExecuteScalar() as string;
        }
        if (last == monthTag) return;

        var periods = Ledger.LoadPeriods(con);
        var (cfg, subject, body) = Program.ReadMailSettings(con);
        var (sent, skipped, errors) = await Mailer.SendReminders(con, periods, cfg, subject, body);
        _log.LogInformation("Otomatik hatırlatma: {Sent} gönderildi, {Skipped} atlandı, {Err} hata", sent, skipped, errors.Count);

        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "UPDATE reminder_state SET last_reminder=$m WHERE id=1";
            cmd.Parameters.AddWithValue("$m", monthTag);
            cmd.ExecuteNonQuery();
        }
    }
}
