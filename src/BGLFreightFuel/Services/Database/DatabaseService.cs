using System.IO;
using BGLFreightFuel.Services.Database.Migrations;
using Microsoft.Data.Sqlite;

namespace BGLFreightFuel.Services.Database;

/// <summary>
/// Local SQLite database service with a versioned migration runner.
/// Har migration apne transaction me apply hoti hai — fail hone par DB half-migrated
/// state me nahi rehti (handover Step-2 requirement: schema update par local DB crash na ho).
/// </summary>
public interface IDatabaseService
{
    /// <summary>Full path of the SQLite database file.</summary>
    string DbPath { get; }

    /// <summary>Creates the database (if missing) and applies pending migrations in order. Idempotent.</summary>
    void Initialize();

    /// <summary>Highest applied schema version; 0 if database is uninitialized.</summary>
    int GetSchemaVersion();

    /// <summary>New unopened connection — caller dispose karega.</summary>
    SqliteConnection CreateConnection();
}

public class DatabaseService : IDatabaseService
{
    /// <summary>Default location: %LOCALAPPDATA%\BGLFreightFuel\data\bgl.sqlite3 (settings/logs pattern — Reports ke liye AppData rule se mukhtalif hai).</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BGLFreightFuel", "data", "bgl.sqlite3");

    private readonly IReadOnlyList<IMigration> _migrations;

    public string DbPath { get; }

    public DatabaseService(string dbPath, IReadOnlyList<IMigration>? migrations = null)
    {
        DbPath = dbPath;
        _migrations = migrations ?? BuiltinMigrations.All;
    }

    public SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString());
        return conn;
    }

    public void Initialize()
    {
        var dir = Path.GetDirectoryName(DbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var conn = CreateConnection();
        conn.Open();

        EnsureVersionTable(conn);

        var applied = ReadAppliedVersions(conn);

        foreach (var migration in _migrations.OrderBy(m => m.Version))
        {
            if (applied.Contains(migration.Version))
            {
                continue;
            }

            using var tx = conn.BeginTransaction();
            try
            {
                Execute(conn, migration.UpSql, tx);
                using var record = conn.CreateCommand();
                record.Transaction = tx;
                record.CommandText = "INSERT INTO schema_version(version, description, applied_at) VALUES ($v, $d, $t)";
                record.Parameters.AddWithValue("$v", migration.Version);
                record.Parameters.AddWithValue("$d", migration.Description);
                record.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
                record.ExecuteNonQuery();
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }
    }

    public int GetSchemaVersion()
    {
        if (!File.Exists(DbPath))
        {
            return 0;
        }

        using var conn = CreateConnection();
        conn.Open();
        var tableExists = Scalar(conn, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='schema_version'");
        if (Convert.ToInt64(tableExists) == 0)
        {
            return 0;
        }

        return (int)Convert.ToInt64(Scalar(conn, "SELECT COALESCE(MAX(version), 0) FROM schema_version"));
    }

    private static void EnsureVersionTable(SqliteConnection conn)
    {
        Execute(conn, """
            CREATE TABLE IF NOT EXISTS schema_version (
                version INTEGER PRIMARY KEY,
                description TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );
            """, transaction: null);
    }

    private static HashSet<int> ReadAppliedVersions(SqliteConnection conn)
    {
        var versions = new HashSet<int>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT version FROM schema_version";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }
        return versions;
    }

    private static void Execute(SqliteConnection conn, string sql, SqliteTransaction? transaction)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() ?? 0L;
    }
}
