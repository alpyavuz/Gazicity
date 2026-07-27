namespace KoopTakip;

/// <summary>Parametreler → Yedekleme ekranında ayarlanan zamanlamaya göre otomatik veritabanı yedeklemesi yapan arka plan görevi.</summary>
public class BackupService : BackgroundService
{
    private readonly ILogger<BackupService> _log;
    private readonly string _dbPath;
    private readonly string _backupsDir;

    public BackupService(ILogger<BackupService> log)
    {
        _log = log;
        _dbPath = Path.Combine(AppContext.BaseDirectory, "koop.db");
        _backupsDir = Path.Combine(AppContext.BaseDirectory, "backups");
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception ex) { _log.LogError(ex, "Otomatik yedekleme görevi hatası"); }
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
        }
    }

    private async Task Tick()
    {
        using var con = Db.Open();
        bool enabled; string frequency; int dayOfWeek, hour, minute; bool destLocal, destDrive; string? lastRunAt;
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = @"SELECT schedule_enabled,schedule_frequency,schedule_day_of_week,schedule_hour,
                                schedule_minute,destination_local,destination_drive,last_run_at FROM backup_settings WHERE id=1";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return;
            enabled = r.GetInt64(0) == 1; frequency = r.GetString(1); dayOfWeek = (int)r.GetInt64(2);
            hour = (int)r.GetInt64(3); minute = (int)r.GetInt64(4);
            destLocal = r.GetInt64(5) == 1; destDrive = r.GetInt64(6) == 1;
            lastRunAt = r.IsDBNull(7) ? null : r.GetString(7);
        }
        if (!enabled || (!destLocal && !destDrive)) return;

        var now = DateTime.Now;
        if (frequency == "weekly" && (int)now.DayOfWeek != dayOfWeek) return;
        if (now.Hour != hour || now.Minute < minute) return;

        string todayTag = now.ToString("yyyy-MM-dd");
        if (lastRunAt == todayTag) return; // bugün zaten çalıştı

        string status;
        try { status = await RunBackup(con, destLocal, destDrive); }
        catch (Exception ex) { status = "Hata: " + ex.Message; }

        using var upd = con.CreateCommand();
        upd.CommandText = "UPDATE backup_settings SET last_run_at=$d, last_run_status=$s WHERE id=1";
        upd.Parameters.AddWithValue("$d", todayTag);
        upd.Parameters.AddWithValue("$s", status);
        upd.ExecuteNonQuery();
        _log.LogInformation("Otomatik yedekleme çalıştı: {Status}", status);
    }

    /// <summary>Belirtilen hedeflere (yerel/Drive) bir yedek alır; Program.cs'teki manuel yedekleme endpoint'i de kullanır.</summary>
    public static async Task<string> RunBackup(Microsoft.Data.Sqlite.SqliteConnection con, bool destLocal, bool destDrive)
    {
        string dbPath = Path.Combine(AppContext.BaseDirectory, "koop.db");
        string backupsDir = Path.Combine(AppContext.BaseDirectory, "backups");
        var parts = new List<string>();
        string? filePath = null;

        if (destLocal || destDrive)
            filePath = Backup.CreateLocalBackup(dbPath, backupsDir, "otomatik-yedek");

        if (destLocal) parts.Add("Yerel: başarılı.");

        if (destDrive && filePath != null)
        {
            var driveCfg = GoogleDrive.ReadConfig(con);
            if (!GoogleDrive.IsConnected(driveCfg))
            {
                parts.Add("Drive: bağlı değil.");
            }
            else
            {
                var (folderId, ferr) = await GoogleDrive.EnsureFolderAsync(driveCfg);
                if (ferr != null) { parts.Add("Drive: " + ferr); }
                else
                {
                    if (folderId != driveCfg.FolderId)
                    {
                        using var upd = con.CreateCommand();
                        upd.CommandText = "UPDATE google_drive_settings SET folder_id=$f WHERE id=1";
                        upd.Parameters.AddWithValue("$f", folderId);
                        upd.ExecuteNonQuery();
                        driveCfg = driveCfg with { FolderId = folderId! };
                    }
                    var uploadErr = await GoogleDrive.UploadFileAsync(driveCfg, filePath);
                    parts.Add(uploadErr == null ? "Drive: başarılı." : "Drive: " + uploadErr);
                }
            }
        }

        if (!destLocal && filePath != null) File.Delete(filePath); // sadece Drive istendiyse yerelde tutma

        return string.Join(" ", parts);
    }
}
