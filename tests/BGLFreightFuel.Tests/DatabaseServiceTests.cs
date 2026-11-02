using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.Database.Migrations;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// SQLite foundation tests — temp file DBs par, real app data ko touch nahi karte.
/// Step 2a acceptance: migration mechanism crash-safe aur idempotent ho.
/// </summary>
public class DatabaseServiceTests : IDisposable
{
    private readonly string _dbPath;

    public DatabaseServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_test_{Guid.NewGuid():N}.sqlite3");
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch (IOException) { /* temp cleanup best-effort */ }
    }

    private DatabaseService CreateService(IReadOnlyList<IMigration>? migrations = null) =>
        new(_dbPath, migrations);

    [Fact]
    public void Initialize_CreatesSchema_And_Records_Latest_Version()
    {
        var db = CreateService();

        db.Initialize();

        db.GetSchemaVersion().Should().Be(BuiltinMigrations.All.Max(m => m.Version));

        using var conn = db.CreateConnection();
        conn.Open();
        var tables = TableNames(conn);
        tables.Should().Contain(new[]
        {
            "freight_rates", "hsd_rates", "daily_impact", "app_settings", "audit_log", "import_runs",
        });
    }

    [Fact]
    public void Initialize_Is_Idempotent_On_Repeated_Runs()
    {
        var db = CreateService();
        db.Initialize();

        db.Initialize();

        db.GetSchemaVersion().Should().Be(BuiltinMigrations.All.Max(m => m.Version));
        using var conn = db.CreateConnection();
        conn.Open();
        var applied = Scalar(conn, "SELECT COUNT(*) FROM schema_version");
        applied.Should().Be(BuiltinMigrations.All.Count, "duplicate version rows na banen");
    }

    [Fact]
    public void Failed_Migration_Rolls_Back_And_Does_Not_Record_Version()
    {
        var db = CreateService();
        db.Initialize();
        var versionBefore = db.GetSchemaVersion();

        var broken = new BrokenMigration(versionBefore + 1);
        var act = () => CreateService(new IMigration[] { broken }).Initialize();

        act.Should().Throw<SqliteException>();
        db.GetSchemaVersion().Should().Be(versionBefore,
            "failed migration record nahi hoti");

        using var conn = db.CreateConnection();
        conn.Open();
        TableNames(conn).Should().NotContain("migration_should_rollback",
            "failed migration ka DDL rollback hona chahiye");
    }

    [Fact]
    public void Pending_Migrations_Applied_In_Version_Order()
    {
        var db = CreateService();
        db.Initialize();

        CreateService(new IMigration[]
        {
            new SimpleMigration(11, "eleventh", "CREATE TABLE third_table (id INTEGER);"),
            new SimpleMigration(10, "tenth", "CREATE TABLE second_table (id INTEGER);"),
        }).Initialize();

        db.GetSchemaVersion().Should().Be(11);
        using var conn = db.CreateConnection();
        conn.Open();
        TableNames(conn).Should().Contain(new[] { "second_table", "third_table" });
    }

    [Fact]
    public void FreightRates_Effective_Date_Is_Unique_Business_Key()
    {
        var db = CreateService();
        db.Initialize();

        using var conn = db.CreateConnection();
        conn.Open();
        Exec(conn, """
            INSERT INTO freight_rates (effective_date, created_at, updated_at)
            VALUES ('2026-09-14', datetime('now'), datetime('now'));
            """);

        var act = () => Exec(conn, """
            INSERT INTO freight_rates (effective_date, created_at, updated_at)
            VALUES ('2026-09-14', datetime('now'), datetime('now'));
            """);

        act.Should().Throw<SqliteException>("one approved record per effective date (BUSINESS_RULES §19)");
    }

    [Fact]
    public void HsdRates_Allows_Duplicate_Start_Dates_For_Flagged_Source_Anomalies()
    {
        var db = CreateService();
        db.Initialize();

        using var conn = db.CreateConnection();
        conn.Open();
        const string insert = """
            INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, data_flag, created_at, updated_at)
            VALUES ('2026-07-23', '2026-07-23', 367.21, 375.04, 'DUPLICATE SOURCE', datetime('now'), datetime('now'));
            """;

        var act = () =>
        {
            Exec(conn, insert);
            Exec(conn, insert);
        };

        act.Should().NotThrow(
            "workbook ki documented 23-Jul duplicate rows visibly import hongi, silently reject nahi");
    }

    private static List<string> TableNames(SqliteConnection conn)
    {
        var names = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names;
    }

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private class SimpleMigration : IMigration
    {
        public SimpleMigration(int version, string description, string upSql)
        {
            Version = version; Description = description; UpSql = upSql;
        }
        public int Version { get; }
        public string Description { get; }
        public string UpSql { get; }
    }

    private class BrokenMigration : IMigration
    {
        public BrokenMigration(int version)
        {
            Version = version;
            Description = "intentionally broken for rollback test";
        }
        public int Version { get; }
        public string Description { get; }
        public string UpSql => "CREATE TABLE migration_should_rollback (id INTEGER); SELECT * FROM table_that_does_not_exist;";
    }
}
