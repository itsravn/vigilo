using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

/// <summary>
/// SQLite bağlantısı ve şema göçleri. WAL modu, synchronous=NORMAL. Bağlantı tek iş parçacığından kullanılır.
/// </summary>
public sealed class VigiloDatabase : IDisposable
{
    /// <summary>Sıralı göçler. Dizinin i. elemanı user_version i → i+1 geçişidir. Var olan göç asla değiştirilmez.</summary>
    private static readonly string[] Migrations =
    [
        // v1: ilk şema.
        """
        CREATE TABLE sensors(
            id          INTEGER PRIMARY KEY,
            key         TEXT NOT NULL UNIQUE,
            hw_type     TEXT NOT NULL,
            hw_name     TEXT NOT NULL,
            sensor_type TEXT NOT NULL,
            name        TEXT NOT NULL,
            unit        TEXT NOT NULL
        );
        -- Ham örnekler: tik başına TEK satır, ts artan anahtar (rowid) olduğu için ekleme hep dosyanın sonuna gider.
        -- data = layouts.sensor_ids sırasıyla float32 (little-endian) dizisi; NaN = o tikte okunmadı.
        CREATE TABLE layouts(
            id         INTEGER PRIMARY KEY,
            sensor_ids BLOB NOT NULL UNIQUE
        );
        CREATE TABLE samples_raw(
            ts        INTEGER PRIMARY KEY,
            layout_id INTEGER NOT NULL,
            data      BLOB NOT NULL
        );
        -- Dakikalık özet: sensör ve saat başına TEK satır; data = 60 dakika × (avg, min, max) float32.
        CREATE TABLE samples_min(
            sensor_id INTEGER NOT NULL,
            hour_ts   INTEGER NOT NULL,
            data      BLOB NOT NULL,
            PRIMARY KEY(sensor_id, hour_ts)
        ) WITHOUT ROWID;
        -- Saatlik özet: zaman öncelikli anahtar, saatte bir sona eklenir.
        CREATE TABLE samples_hour(
            ts        INTEGER NOT NULL,
            sensor_id INTEGER NOT NULL,
            avg       REAL NOT NULL,
            min       REAL NOT NULL,
            max       REAL NOT NULL,
            PRIMARY KEY(ts, sensor_id)
        ) WITHOUT ROWID;
        CREATE TABLE events(
            id        INTEGER PRIMARY KEY,
            ts        INTEGER NOT NULL,
            kind      TEXT NOT NULL,
            severity  INTEGER NOT NULL,
            sensor_id INTEGER,
            message   TEXT NOT NULL
        );
        CREATE INDEX ix_events_ts ON events(ts);
        CREATE TABLE sessions(
            id           INTEGER PRIMARY KEY,
            start_ts     INTEGER NOT NULL,
            end_ts       INTEGER,
            process_name TEXT,
            summary_json TEXT
        );
        CREATE TABLE meta(
            key   TEXT PRIMARY KEY,
            value INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,

        // v2: sağlık motoru. Olaylara kural anahtarı, bitiş, değer/referans ve bildirim durumu; kural durumları.
        """
        ALTER TABLE events ADD COLUMN rule_key TEXT;
        ALTER TABLE events ADD COLUMN end_ts INTEGER;
        ALTER TABLE events ADD COLUMN value REAL;
        ALTER TABLE events ADD COLUMN reference REAL;
        ALTER TABLE events ADD COLUMN notified INTEGER NOT NULL DEFAULT 0;
        CREATE INDEX ix_events_unnotified ON events(notified) WHERE notified = 0;
        CREATE TABLE health_state(
            rule_key       TEXT PRIMARY KEY,
            active         INTEGER NOT NULL,
            since_ts       INTEGER NOT NULL,
            last_fired_ts  INTEGER NOT NULL,
            inactive_since INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,

        // v3: oyun oturumu özeti sayısal sütunlarda (JSON yok); açık oturum end_ts NULL.
        """
        ALTER TABLE sessions ADD COLUMN cpu_temp_avg REAL;
        ALTER TABLE sessions ADD COLUMN cpu_temp_max REAL;
        ALTER TABLE sessions ADD COLUMN cpu_load_avg REAL;
        ALTER TABLE sessions ADD COLUMN gpu_temp_avg REAL;
        ALTER TABLE sessions ADD COLUMN gpu_temp_max REAL;
        ALTER TABLE sessions ADD COLUMN gpu_load_avg REAL;
        ALTER TABLE sessions ADD COLUMN throttles INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE sessions ADD COLUMN incomplete INTEGER NOT NULL DEFAULT 0;
        CREATE INDEX ix_sessions_start ON sessions(start_ts);
        """,
    ];

    public static int LatestVersion => Migrations.Length;

    private VigiloDatabase(SqliteConnection connection, string path)
    {
        Connection = connection;
        Path = path;
    }

    public SqliteConnection Connection { get; }

    public string Path { get; }

    /// <summary>Varsayılan konum: %LOCALAPPDATA%\Vigilo\vigilo.db</summary>
    public static string DefaultPath =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigilo", "vigilo.db");

    /// <summary>
    /// Geçmiş sorguları için ayrı, salt okunur bağlantı. WAL sayesinde yazıcıyla eşzamanlı okunabilir.
    /// Yazıcı bağlantısı (<see cref="Connection"/>) yalnızca StorageWorker iş parçacığında kullanılır;
    /// UI bu bağlantıyı kullanmalıdır.
    /// </summary>
    public static SqliteConnection OpenReader(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA cache_size=-512;"; // panel açıkken RAM: varsayılan 2 MB yerine 512 KB
            cmd.ExecuteNonQuery();
        }

        return connection;
    }

    public static VigiloDatabase Open(string path) => Open(path, LatestVersion);

    /// <summary>Testler için: şemayı yalnızca belirtilen sürüme kadar göç ettirir (eski sürümden yükseltme testi).</summary>
    internal static VigiloDatabase Open(string path, int targetVersion)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        // cache_size: yazma yalnızca sona ekleme; varsayılan 2 MB önbellek yerine 512 KB yeter (RAM bütçesi).
        Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=OFF; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-512;");

        var db = new VigiloDatabase(connection, path);
        db.Migrate(targetVersion);
        return db;
    }

    public int UserVersion
    {
        get
        {
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public long GetMeta(string key, long fallback) => GetMeta(Connection, key, fallback);

    public static long GetMeta(SqliteConnection connection, string key, long fallback)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        object? result = cmd.ExecuteScalar();
        return result is long value ? value : fallback;
    }

    public void SetMeta(string key, long value, SqliteTransaction? transaction = null)
    {
        using var cmd = Connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        try
        {
            if (Connection.State == System.Data.ConnectionState.Open)
            {
                Execute(Connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            }
        }
        catch (SqliteException)
        {
            // Kapanışta checkpoint başarısız olursa WAL bir sonraki açılışta uygulanır; veri kaybı yok.
        }

        Connection.Dispose();
    }

    private void Migrate(int targetVersion)
    {
        int version = UserVersion;
        if (version > LatestVersion)
        {
            throw new InvalidOperationException(
                $"Veritabanı sürümü ({version}) bu Vigilo sürümünden ({LatestVersion}) yeni. Lütfen Vigilo'yu güncelleyin.");
        }

        for (int v = version; v < Math.Min(targetVersion, LatestVersion); v++)
        {
            using var tx = Connection.BeginTransaction();
            Execute(Connection, Migrations[v], tx);
            Execute(Connection, $"PRAGMA user_version = {v + 1};", tx);
            tx.Commit();
        }
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
