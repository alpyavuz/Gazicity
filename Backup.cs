using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>SQLite'ın çevrimiçi yedekleme API'si (BackupDatabase) ile güvenli, tutarlı yedek alma ve geri yükleme.</summary>
public static class Backup
{
    public record BackupFile(string Name, long SizeBytes, DateTime CreatedAt);

    /// <summary>Canlı veritabanının tutarlı bir anlık kopyasını (WAL dahil) yedekler klasörüne alır.</summary>
    public static string CreateLocalBackup(string liveDbPath, string backupsDir, string? prefix = null)
    {
        Directory.CreateDirectory(backupsDir);
        string fileName = $"{prefix ?? "koop-yedek"}-{DateTime.Now:yyyyMMdd-HHmmss}.db";
        string destPath = Path.Combine(backupsDir, fileName);

        using var source = new SqliteConnection($"Data Source={liveDbPath};Pooling=False");
        source.Open();
        using var dest = new SqliteConnection($"Data Source={destPath};Pooling=False");
        dest.Open();
        source.BackupDatabase(dest);
        SqliteConnection.ClearAllPools();
        return destPath;
    }

    /// <summary>Yedekler klasöründeki .db dosyalarını (en yeni önce) listeler.</summary>
    public static List<BackupFile> ListLocalBackups(string backupsDir)
    {
        if (!Directory.Exists(backupsDir)) return new();
        return Directory.GetFiles(backupsDir, "*.db")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new BackupFile(f.Name, f.Length, f.LastWriteTime))
            .ToList();
    }

    /// <summary>
    /// Verilen kaynak yedek dosyasından canlı veritabanına geri yükleme yapar. Geri yüklemeden önce
    /// mevcut veriyi otomatik olarak ayrı bir "güvenlik yedeği" olarak saklar (yanlış yedek seçilirse
    /// eski duruma dönülebilsin diye). Döndürülen değer, bu güvenlik yedeğinin dosya adıdır.
    /// </summary>
    public static string RestoreFromFile(string sourceFilePath, string liveDbPath, string backupsDir)
    {
        string safetyPath = CreateLocalBackup(liveDbPath, backupsDir, prefix: "guvenlik-geri-yukleme-oncesi");

        using var source = new SqliteConnection($"Data Source={sourceFilePath};Mode=ReadOnly;Pooling=False");
        source.Open();
        using var dest = new SqliteConnection($"Data Source={liveDbPath};Pooling=False");
        dest.Open();
        source.BackupDatabase(dest);
        SqliteConnection.ClearAllPools();

        return Path.GetFileName(safetyPath);
    }
}
