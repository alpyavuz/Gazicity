using Microsoft.Data.Sqlite;

namespace KoopTakip;

/// <summary>SQLite veri erişim katmanı (basit, bağımlılıksız).</summary>
public static class Db
{
    private static string _connStr = "Data Source=koop.db";

    public static void Init(string dbPath)
    {
        _connStr = $"Data Source={dbPath}";
        using var con = Open();
        Exec(con, @"
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS users(
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                kod        TEXT,
                name       TEXT NOT NULL,
                username   TEXT NOT NULL UNIQUE,
                pass_hash  TEXT NOT NULL,
                pass_salt  TEXT NOT NULL,
                email      TEXT,
                is_admin   INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS transactions(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id     INTEGER NOT NULL,
                kind        TEXT NOT NULL,           -- 'borc' | 'odeme'
                date        TEXT NOT NULL,           -- YYYY-MM-DD
                amount      REAL NOT NULL,
                type        TEXT,
                description TEXT,
                created_at  TEXT NOT NULL,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS reminder_state(
                id            INTEGER PRIMARY KEY CHECK(id=1),
                last_reminder TEXT
            );
            INSERT OR IGNORE INTO reminder_state(id) VALUES(1);
            CREATE TABLE IF NOT EXISTS contact_change_log(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                user_id     INTEGER NOT NULL,
                kod         TEXT,
                name        TEXT NOT NULL,
                old_email   TEXT, old_phone   TEXT, old_address TEXT,
                new_email   TEXT, new_phone   TEXT, new_address TEXT,
                changed_at  TEXT NOT NULL,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS mail_settings(
                id                INTEGER PRIMARY KEY CHECK(id=1),
                smtp_host         TEXT NOT NULL DEFAULT '',
                smtp_port         INTEGER NOT NULL DEFAULT 587,
                smtp_user         TEXT NOT NULL DEFAULT '',
                smtp_password     TEXT NOT NULL DEFAULT '',
                smtp_from         TEXT NOT NULL DEFAULT '',
                smtp_from_name    TEXT NOT NULL DEFAULT 'Kooperatif Aidat Takip',
                smtp_use_starttls INTEGER NOT NULL DEFAULT 1,
                reminder_subject  TEXT NOT NULL DEFAULT '',
                reminder_body     TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS tx_types(
                id   INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                kind TEXT NOT NULL   -- 'borc' | 'odeme'
            );
            CREATE TABLE IF NOT EXISTS ai_settings(
                id       INTEGER PRIMARY KEY CHECK(id=1),
                api_key  TEXT NOT NULL DEFAULT '',
                model    TEXT NOT NULL DEFAULT 'claude-sonnet-5'
            );
            INSERT OR IGNORE INTO ai_settings(id) VALUES(1);
            CREATE TABLE IF NOT EXISTS mail_templates(
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                name             TEXT NOT NULL,
                subject          TEXT NOT NULL DEFAULT '',
                body             TEXT NOT NULL DEFAULT '',
                attach_statement INTEGER NOT NULL DEFAULT 0,
                created_at       TEXT NOT NULL,
                updated_at       TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS units(
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                blok_daire TEXT NOT NULL,
                room_count TEXT NOT NULL,          -- '1+1' | '2+1' | '3+1'
                m2         REAL,
                price_2022 REAL,
                user_id    INTEGER,                -- NULL = 'KOOPERATİF' (belirli bir üyeye ait değil)
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE SET NULL
            );
            CREATE TABLE IF NOT EXISTS expenses(
                id              INTEGER PRIMARY KEY AUTOINCREMENT,
                payment_date    TEXT NOT NULL,
                payment_amount  REAL NOT NULL,
                expense_date    TEXT NOT NULL,
                invoice_no      TEXT,
                description     TEXT,
                expense_amount  REAL NOT NULL,
                created_at      TEXT NOT NULL,
                updated_at      TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS coop_debts(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                creditor    TEXT NOT NULL,
                description TEXT,
                amount      REAL NOT NULL,
                created_at  TEXT NOT NULL,
                updated_at  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS fixed_assets(
                id               INTEGER PRIMARY KEY AUTOINCREMENT,
                name             TEXT NOT NULL,
                quantity         REAL NOT NULL,
                purchase_date    TEXT NOT NULL,
                purchase_amount  REAL NOT NULL,
                description      TEXT,
                created_at       TEXT NOT NULL,
                updated_at       TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS receipts(
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                tx_id      INTEGER NOT NULL UNIQUE,
                receipt_no TEXT NOT NULL UNIQUE,
                seq        INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                FOREIGN KEY(tx_id) REFERENCES transactions(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS receipt_settings(
                id           INTEGER PRIMARY KEY CHECK(id=1),
                next_seq     INTEGER NOT NULL DEFAULT 1,
                mail_subject TEXT NOT NULL DEFAULT '',
                mail_body    TEXT NOT NULL DEFAULT ''
            );
            INSERT OR IGNORE INTO receipt_settings(id) VALUES(1);
            CREATE TABLE IF NOT EXISTS backup_settings(
                id                   INTEGER PRIMARY KEY CHECK(id=1),
                schedule_enabled     INTEGER NOT NULL DEFAULT 0,
                schedule_frequency   TEXT NOT NULL DEFAULT 'daily',   -- 'daily' | 'weekly'
                schedule_day_of_week INTEGER NOT NULL DEFAULT 0,      -- 0=Pazar..6=Cumartesi (weekly ise)
                schedule_hour        INTEGER NOT NULL DEFAULT 2,
                schedule_minute      INTEGER NOT NULL DEFAULT 0,
                destination_local    INTEGER NOT NULL DEFAULT 1,
                destination_drive    INTEGER NOT NULL DEFAULT 0,
                last_run_at          TEXT,
                last_run_status      TEXT
            );
            INSERT OR IGNORE INTO backup_settings(id) VALUES(1);
            CREATE TABLE IF NOT EXISTS google_drive_settings(
                id              INTEGER PRIMARY KEY CHECK(id=1),
                client_id       TEXT NOT NULL DEFAULT '',
                client_secret   TEXT NOT NULL DEFAULT '',
                refresh_token   TEXT NOT NULL DEFAULT '',
                folder_id       TEXT NOT NULL DEFAULT '',
                connected_email TEXT NOT NULL DEFAULT ''
            );
            INSERT OR IGNORE INTO google_drive_settings(id) VALUES(1);
            CREATE TABLE IF NOT EXISTS scheduled_bulk_debts(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                date        TEXT NOT NULL,
                amount      REAL NOT NULL,
                type        TEXT,
                description TEXT,
                created_at  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS crm_assignees(
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                name       TEXT NOT NULL,
                color      TEXT NOT NULL DEFAULT '#4f7cf0',
                user_id    INTEGER,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                FOREIGN KEY(user_id) REFERENCES users(id) ON DELETE SET NULL
            );
            CREATE TABLE IF NOT EXISTS crm_tasks(
                id          INTEGER PRIMARY KEY AUTOINCREMENT,
                title       TEXT NOT NULL,
                description TEXT,
                priority    TEXT NOT NULL DEFAULT 'onemli',
                assignee_id INTEGER,
                due_date    TEXT,
                status      TEXT NOT NULL DEFAULT 'acik',
                closed_at   TEXT,
                created_at  TEXT NOT NULL,
                updated_at  TEXT NOT NULL,
                FOREIGN KEY(assignee_id) REFERENCES crm_assignees(id) ON DELETE SET NULL
            );
            CREATE TABLE IF NOT EXISTS crm_task_files(
                id            INTEGER PRIMARY KEY AUTOINCREMENT,
                task_id       INTEGER NOT NULL,
                stored_name   TEXT NOT NULL,
                original_name TEXT NOT NULL,
                content_type  TEXT,
                size          INTEGER NOT NULL,
                uploaded_at   TEXT NOT NULL,
                FOREIGN KEY(task_id) REFERENCES crm_tasks(id) ON DELETE CASCADE
            );
        ");

        MigrateParamsTable(con);
        MigrateUserContactColumns(con);
        MigrateTransactionSourceColumn(con);
        MigrateMailTemplateColumns(con);
        SeedMailSettings(con);
        SeedTxTypes(con);
        SeedReceiptSettings(con);
        BackfillReceiptNumbers(con);

        // İlk kurulum: varsayılan yönetici admin/admin
        var count = Convert.ToInt64(Scalar(con, "SELECT COUNT(*) FROM users"));
        if (count == 0)
        {
            var (hash, salt) = Auth.HashPassword("admin");
            using var cmd = con.CreateCommand();
            cmd.CommandText = @"INSERT INTO users(kod,name,username,pass_hash,pass_salt,email,is_admin)
                                VALUES('ADMIN','Yönetici','admin',$h,$s,'',1)";
            cmd.Parameters.AddWithValue("$h", hash);
            cmd.Parameters.AddWithValue("$s", salt);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 'params' tablosunu tarih aralığı bazlı faiz oranı listesi (id, start_date, end_date, rate) şeklinde kurar.
    /// Eski tekil şemadan (monthly_interest/last_reminder) ve ara sürümdeki ayrı 'interest_rates' tablosundan
    /// veri kaybı olmadan geçiş yapar.
    /// </summary>
    private static void MigrateParamsTable(SqliteConnection con)
    {
        bool TableExists(string name) =>
            Convert.ToInt64(Scalar(con, $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{name}'")) > 0;
        bool ColumnExists(string table, string column) =>
            Convert.ToInt64(Scalar(con, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'")) > 0;

        double legacyRate = 0;
        bool hasLegacyRate = false;

        // Eski tekil 'params' tablosu (monthly_interest/last_reminder) varsa: değerlerini al ve tabloyu kaldır.
        if (TableExists("params") && !ColumnExists("params", "start_date"))
        {
            var lastReminder = Scalar(con, "SELECT last_reminder FROM params WHERE id=1") as string;
            if (!string.IsNullOrEmpty(lastReminder))
            {
                using var cmd = con.CreateCommand();
                cmd.CommandText = "UPDATE reminder_state SET last_reminder=$v WHERE id=1";
                cmd.Parameters.AddWithValue("$v", lastReminder);
                cmd.ExecuteNonQuery();
            }
            legacyRate = Convert.ToDouble(Scalar(con, "SELECT monthly_interest FROM params WHERE id=1") ?? 0.0);
            hasLegacyRate = legacyRate > 0;
            Exec(con, "DROP TABLE params;");
        }

        // Yeni çok satırlı 'params' tablosu (faiz oranı tanımları)
        Exec(con, @"CREATE TABLE IF NOT EXISTS params(
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            start_date TEXT NOT NULL,
            end_date   TEXT NOT NULL,
            rate       REAL NOT NULL
        );");

        // Ara sürümde ayrı bir 'interest_rates' tablosu oluşturulduysa içeriğini 'params'a taşı ve kaldır.
        if (TableExists("interest_rates"))
        {
            Exec(con, "INSERT INTO params(start_date,end_date,rate) SELECT start_date,end_date,rate FROM interest_rates;");
            Exec(con, "DROP TABLE interest_rates;");
            hasLegacyRate = false; // interest_rates içeriği zaten taşındı, tekrar eklenmesin
        }

        // Doğrudan en eski şemadan geçiliyorsa (ara sürüm hiç çalışmadıysa) eski tekil oranı koru.
        if (hasLegacyRate && Convert.ToInt64(Scalar(con, "SELECT COUNT(*) FROM params")) == 0)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "INSERT INTO params(start_date,end_date,rate) VALUES('1900-01-01','2100-12-31',$r)";
            cmd.Parameters.AddWithValue("$r", legacyRate);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>'mail_settings' tablosuna (yoksa) örnek hatırlatma şablonuyla varsayılan satırı ekler.</summary>
    private static void SeedMailSettings(SqliteConnection con)
    {
        if (Convert.ToInt64(Scalar(con, "SELECT COUNT(*) FROM mail_settings WHERE id=1")) > 0) return;

        const string defaultSubject = "Aidat Borç Hatırlatması";
        const string defaultBody = @"<div style='font-family:Arial,sans-serif'>
  <p>Sayın <b>{{ad}}</b>,</p>
  <p>Kooperatif aidat hesabınızdaki güncel durum aşağıdadır:</p>
  <table cellpadding='6' style='border-collapse:collapse'>
    <tr><td>Toplam Borç</td><td align='right'>{{toplam_borc}}</td></tr>
    <tr><td>Toplam Ödeme</td><td align='right'>{{toplam_odeme}}</td></tr>
    <tr><td>Toplam Faiz</td><td align='right'>{{toplam_faiz}}</td></tr>
    <tr><td><b>Kalan Bakiye</b></td><td align='right'><b>{{bakiye}}</b></td></tr>
  </table>
  <p>Ödemenizi en kısa sürede yapmanızı rica ederiz.</p>
  <p style='color:#888;font-size:12px'>Bu e-posta Kooperatif Aidat Takip Sistemi tarafından otomatik gönderilmiştir.</p>
</div>";

        using var cmd = con.CreateCommand();
        cmd.CommandText = @"INSERT INTO mail_settings(id,reminder_subject,reminder_body) VALUES(1,$s,$b)";
        cmd.Parameters.AddWithValue("$s", defaultSubject);
        cmd.Parameters.AddWithValue("$b", defaultBody);
        cmd.ExecuteNonQuery();
    }

    /// <summary>'tx_types' tablosu boşsa, mevcut hareketlerde geçen benzersiz tip/tür ikililerini tohumlar.</summary>
    private static void SeedTxTypes(SqliteConnection con)
    {
        if (Convert.ToInt64(Scalar(con, "SELECT COUNT(*) FROM tx_types")) > 0) return;
        Exec(con, @"INSERT INTO tx_types(name,kind)
                    SELECT DISTINCT TRIM(type), kind FROM transactions
                    WHERE type IS NOT NULL AND TRIM(type)<>'' AND kind IN ('borc','odeme')");
    }

    /// <summary>'receipt_settings' satırına (boşsa) varsayılan makbuz e-posta şablonunu ekler.</summary>
    private static void SeedReceiptSettings(SqliteConnection con)
    {
        var existing = Scalar(con, "SELECT mail_subject FROM receipt_settings WHERE id=1") as string;
        if (!string.IsNullOrEmpty(existing)) return;

        const string subject = "Ödeme Makbuzunuz - {{makbuz_no}}";
        const string body = @"<div style='font-family:Arial,sans-serif'>
  <p>Sayın <b>{{ad}}</b>,</p>
  <p>{{odeme_tarihi}} tarihli <b>{{odeme_tutari}}</b> tutarındaki ödemenize ait dijital makbuzunuz ekte yer almaktadır.</p>
  <p>Makbuz No: <b>{{makbuz_no}}</b></p>
  <p style='color:#888;font-size:12px'>Bu e-posta Kooperatif Aidat Takip Sistemi tarafından otomatik gönderilmiştir.</p>
</div>";
        using var cmd = con.CreateCommand();
        cmd.CommandText = "UPDATE receipt_settings SET mail_subject=$s, mail_body=$b WHERE id=1";
        cmd.Parameters.AddWithValue("$s", subject);
        cmd.Parameters.AddWithValue("$b", body);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 'receipts' tablosu boşsa, mevcut tüm 'odeme' hareketlerine tarih sırasına göre geriye dönük
    /// sıralı makbuz numarası (DKN-000001, ...) atar. Böylece içe aktarılan geçmiş ödemeler de
    /// makbuz ekranında/üye ve admin makbuz butonlarında erişilebilir olur.
    /// </summary>
    private static void BackfillReceiptNumbers(SqliteConnection con)
    {
        if (Convert.ToInt64(Scalar(con, "SELECT COUNT(*) FROM receipts")) > 0) return;

        var txIds = new List<long>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id FROM transactions WHERE kind='odeme' ORDER BY date, id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) txIds.Add(r.GetInt64(0));
        }
        if (txIds.Count == 0) return;

        using var tx = con.BeginTransaction();
        int seq = 1;
        var now = DateTime.UtcNow.ToString("o");
        foreach (var txId in txIds)
        {
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO receipts(tx_id,receipt_no,seq,created_at) VALUES($t,$n,$s,$c)";
            cmd.Parameters.AddWithValue("$t", txId);
            cmd.Parameters.AddWithValue("$n", "DKN-" + seq.ToString("D6"));
            cmd.Parameters.AddWithValue("$s", seq);
            cmd.Parameters.AddWithValue("$c", now);
            cmd.ExecuteNonQuery();
            seq++;
        }
        using (var cmd = con.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE receipt_settings SET next_seq=$n WHERE id=1";
            cmd.Parameters.AddWithValue("$n", seq);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Eski 'users' tablosuna telefon/adres sütunlarını (yoksa) ekler.</summary>
    private static void MigrateUserContactColumns(SqliteConnection con)
    {
        bool ColumnExists(string table, string column) =>
            Convert.ToInt64(Scalar(con, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'")) > 0;

        if (!ColumnExists("users", "phone")) Exec(con, "ALTER TABLE users ADD COLUMN phone TEXT;");
        if (!ColumnExists("users", "address")) Exec(con, "ALTER TABLE users ADD COLUMN address TEXT;");
    }

    /// <summary>Eski 'transactions' tablosuna, hareketin toplu borçlandırmadan mı yoksa tekil girişten mi
    /// geldiğini ayırt eden 'source' sütununu (yoksa) ekler. Dashboard'daki "son toplu borçlandırma tarihi"
    /// bu alana göre hesaplanır.</summary>
    private static void MigrateTransactionSourceColumn(SqliteConnection con)
    {
        bool ColumnExists(string table, string column) =>
            Convert.ToInt64(Scalar(con, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'")) > 0;

        if (!ColumnExists("transactions", "source"))
            Exec(con, "ALTER TABLE transactions ADD COLUMN source TEXT NOT NULL DEFAULT 'manual';");
    }

    /// <summary>Eski 'mail_templates' tablosuna ekstre-eki bayrağını (yoksa) ekler.</summary>
    private static void MigrateMailTemplateColumns(SqliteConnection con)
    {
        bool ColumnExists(string table, string column) =>
            Convert.ToInt64(Scalar(con, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'")) > 0;

        if (!ColumnExists("mail_templates", "attach_statement"))
            Exec(con, "ALTER TABLE mail_templates ADD COLUMN attach_statement INTEGER NOT NULL DEFAULT 0;");
    }

    public static SqliteConnection Open()
    {
        var con = new SqliteConnection(_connStr);
        con.Open();
        using var pragma = con.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return con;
    }

    public static void Exec(SqliteConnection con, string sql)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection con, string sql)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
