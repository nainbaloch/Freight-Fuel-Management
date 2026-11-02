using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.Services.Monitoring;

public enum HealthStatus { Pass, Warn, Fail }

/// <summary>Ek health check ka natija — status + detail + optional safe-repair action id.</summary>
public class HealthCheckResult
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public HealthStatus Status { get; init; }
    public string Detail { get; init; } = "";

    /// <summary>RepairService ke safe action id (null = manual review guidance).</summary>
    public string? RepairAction { get; init; }

    /// <summary>"Repair" button ka label (null = button hidden).</summary>
    public string? RepairLabel { get; init; }
}

public class SystemHealthReport
{
    public DateTime CheckedAt { get; init; } = DateTime.Now;
    public IReadOnlyList<HealthCheckResult> Checks { get; init; } = Array.Empty<HealthCheckResult>();
    public int FailCount => Checks.Count(c => c.Status == HealthStatus.Fail);
    public int WarnCount => Checks.Count(c => c.Status == HealthStatus.Warn);
    public int PassCount => Checks.Count(c => c.Status == HealthStatus.Pass);
    public bool AllGood => FailCount == 0 && WarnCount == 0;
}

public interface IHealthCheckEngine
{
    SystemHealthReport RunAll();
}

/// <summary>
/// BGL System Doctor ka diagnostic engine — software ko MONITOR + DIAGNOSE karta hai:
/// (1) Database integrity (PRAGMA integrity_check)
/// (2) Background service — PSO auto-sync heartbeat (app_settings pso_last_sync_*)
/// (3) Rate mismatch pending (audit_log pso_sync ERROR — user approval wale)
/// (4) Duplicate PSO rows (repairable)
/// (5) Invalid HSD date ranges (End &lt; Start — Fuel menu se manual fix)
/// (6) Freight duplicate effective dates
/// (7) Error log health (aakhri 24 ghante ke CRITICAL/ERROR)
/// (8) Daily Impact freshness (PSO unreachable ho to stale hoti hai)
/// (9) DB size (vacuum hint — repairable)
/// Rules: koi bhi check business data modify NAHI karta — sirf parhta hai. Repairs alag service me.
/// </summary>
public class HealthCheckEngine : IHealthCheckEngine
{
    private readonly IDatabaseService _database;
    private readonly IErrorLogService _errorLog;

    public HealthCheckEngine(IDatabaseService database, IErrorLogService errorLog)
    {
        _database = database;
        _errorLog = errorLog;
    }

    public SystemHealthReport RunAll()
    {
        var checks = new List<HealthCheckResult>();
        using var conn = _database.CreateConnection();
        conn.Open();

        checks.Add(CheckDbIntegrity(conn));
        checks.Add(CheckPsoHeartbeat(conn));
        var mismatchCheck = CheckRateMismatches(conn);
        checks.Add(mismatchCheck);
        checks.Add(CheckDuplicatePsoRows(conn));
        checks.Add(CheckInvalidHsdRanges(conn));
        checks.Add(CheckDuplicateFreightDates(conn));
        checks.Add(CheckErrorLog());
        checks.Add(CheckDailyFreshness(conn));
        checks.Add(CheckDbSize(conn));

        return new SystemHealthReport { Checks = checks };
    }

    private static HealthCheckResult CheckDbIntegrity(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        var result = cmd.ExecuteScalar()?.ToString() ?? "";
        return result == "ok"
            ? new HealthCheckResult { Id = "db_integrity", Title = "Database integrity", Status = HealthStatus.Pass, Detail = "SQLite integrity_check = ok" }
            : new HealthCheckResult { Id = "db_integrity", Title = "Database integrity", Status = HealthStatus.Fail, Detail = "Integrity issue: " + result };
    }

    private HealthCheckResult CheckPsoHeartbeat(SqliteConnection conn)
    {
        var (at, result) = ReadSettings(conn, "pso_last_sync_at", "pso_last_sync_result");
        if (at is null)
        {
            return new HealthCheckResult
            {
                Id = "pso_heartbeat", Title = "Background service — PSO auto-sync", Status = HealthStatus.Warn,
                Detail = "PSO sync abhi tak nahi chala (app nayi launch hui ya network slow). 15 second me pehli koshish hoti hai, phir har 2 ghante.",
                RepairAction = "force_pso_sync", RepairLabel = "Abhi sync karein",
            };
        }

        if (!DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastRun))
        {
            return new HealthCheckResult { Id = "pso_heartbeat", Title = "Background service — PSO auto-sync", Status = HealthStatus.Warn, Detail = "Heartbeat corrupt: " + at };
        }

        var age = DateTime.UtcNow - lastRun;
        var ageText = age.TotalHours >= 1 ? $"{age.TotalHours:0.0} ghante" : $"{age.TotalMinutes:0} minute";

        if (result is not null && result.StartsWith("FAIL", StringComparison.Ordinal))
        {
            return new HealthCheckResult
            {
                Id = "pso_heartbeat", Title = "Background service — PSO auto-sync", Status = HealthStatus.Fail,
                Detail = $"Aakhri sync ({ageText} pehle) FAIL hui: {result[5..]}",
                RepairAction = "force_pso_sync", RepairLabel = "Dobara koshish",
            };
        }

        if (age > TimeSpan.FromHours(3))
        {
            return new HealthCheckResult
            {
                Id = "pso_heartbeat", Title = "Background service — PSO auto-sync", Status = HealthStatus.Warn,
                Detail = $"Aakhri sync {ageText} pehle hui (normal 2 ghanta) — app soya hua ya network masla",
                RepairAction = "force_pso_sync", RepairLabel = "Abhi sync karein",
            };
        }

        return new HealthCheckResult
        {
            Id = "pso_heartbeat", Title = "Background service — PSO auto-sync", Status = HealthStatus.Pass,
            Detail = $"Zinda — aakhri sync {ageText} pehle. {(result is null ? "" : result.Length > 200 ? result[..200] : result)}",
        };
    }

    private static HealthCheckResult CheckRateMismatches(SqliteConnection conn)
    {
        var messages = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT ts, message FROM audit_log WHERE category = 'pso_sync' AND level = 'ERROR' ORDER BY id DESC LIMIT 10";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                messages.Add($"{r.GetValue(0)}: {r.GetValue(1)}");
            }
        }

        return messages.Count == 0
            ? new HealthCheckResult { Id = "rate_mismatch", Title = "Rate mismatch (user approval pending)", Status = HealthStatus.Pass, Detail = "Koi pending mismatch nahi" }
            : new HealthCheckResult
            {
                Id = "rate_mismatch", Title = "Rate mismatch (user approval pending)", Status = HealthStatus.Warn,
                Detail = string.Join("\n", messages) + "\n→ PSO official source hai; approve karein to manual correction hogi (data kabhi khud nahi badalta).",
            };
    }

    private static HealthCheckResult CheckDuplicatePsoRows(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM (
                SELECT start_date, new_rate, COUNT(*) c FROM hsd_rates
                WHERE deleted_at IS NULL AND source_sheet = 'PSO'
                GROUP BY start_date, new_rate HAVING c > 1
            )
            """;
        var duplicates = (long)(cmd.ExecuteScalar() ?? 0L);
        return duplicates == 0
            ? new HealthCheckResult { Id = "pso_duplicates", Title = "PSO duplicate rows", Status = HealthStatus.Pass, Detail = "Koi duplicate PSO row nahi" }
            : new HealthCheckResult
            {
                Id = "pso_duplicates", Title = "PSO duplicate rows", Status = HealthStatus.Fail,
                Detail = $"{duplicates} duplicate PSO row(s) mili — safe auto-dedupe ho sakti hai (pehli row rakhi jayegi)",
                RepairAction = "dedupe_pso", RepairLabel = "Auto-repair (dedupe)",
            };
    }

    private static HealthCheckResult CheckInvalidHsdRanges(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM hsd_rates WHERE deleted_at IS NULL AND end_date IS NOT NULL AND end_date < start_date";
        var invalid = (long)(cmd.ExecuteScalar() ?? 0L);
        return invalid == 0
            ? new HealthCheckResult { Id = "hsd_ranges", Title = "HSD date ranges", Status = HealthStatus.Pass, Detail = "Tamam End dates valid hain" }
            : new HealthCheckResult
            {
                Id = "hsd_ranges", Title = "HSD date ranges", Status = HealthStatus.Warn,
                Detail = $"{invalid} row(s) me End date Start se pehle hai — Fuel/Diesel menu se Edit kar ke theek karein (auto-fix nahi hota, source values protected hain)",
            };
    }

    private static HealthCheckResult CheckDuplicateFreightDates(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM (
                SELECT effective_date, COUNT(*) c FROM freight_rates
                WHERE deleted_at IS NULL GROUP BY effective_date HAVING c > 1
            )
            """;
        var duplicates = (long)(cmd.ExecuteScalar() ?? 0L);
        return duplicates == 0
            ? new HealthCheckResult { Id = "freight_dates", Title = "Freight effective dates", Status = HealthStatus.Pass, Detail = "Koi duplicate effective date nahi" }
            : new HealthCheckResult
            {
                Id = "freight_dates", Title = "Freight effective dates", Status = HealthStatus.Warn,
                Detail = $"{duplicates} duplicate effective date(s) — Freight Rates menu se review karein",
            };
    }

    private HealthCheckResult CheckErrorLog()
    {
        try
        {
            var path = _errorLog.LogFilePath;
            if (!File.Exists(path))
            {
                return new HealthCheckResult { Id = "error_log", Title = "Error log", Status = HealthStatus.Pass, Detail = "Koi error log nahi — koi crash/exception nahi hui" };
            }

            var cutoff = DateTime.Now.AddHours(-24);
            var criticals = new List<string>();
            var errorCount = 0;
            foreach (var line in File.ReadLines(path))
            {
                if (line.Contains("CRITICAL", StringComparison.Ordinal) && DateTime.TryParse(line[..19], out var ts) && ts >= cutoff)
                {
                    criticals.Add(line.Length > 160 ? line[..160] : line);
                }
                else if (line.Contains("\tERROR\t", StringComparison.Ordinal))
                {
                    errorCount++;
                }
            }

            return criticals.Count == 0
                ? new HealthCheckResult { Id = "error_log", Title = "Error log", Status = HealthStatus.Pass, Detail = $"24 ghante me koi CRITICAL nahi (purane ERROR entries: {errorCount})" }
                : new HealthCheckResult
                {
                    Id = "error_log", Title = "Error log", Status = HealthStatus.Fail,
                    Detail = $"24 ghante me {criticals.Count} CRITICAL:\n" + string.Join("\n", criticals.Take(3)) + "\n→ Log saf karna safe repair hai (backup ke sath)",
                    RepairAction = "clear_error_log", RepairLabel = "Log saf karein (backup)",
                };
        }
        catch (Exception ex)
        {
            return new HealthCheckResult { Id = "error_log", Title = "Error log", Status = HealthStatus.Warn, Detail = "Log parh nahi saka: " + ex.Message };
        }
    }

    private static HealthCheckResult CheckDailyFreshness(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MAX(impact_date) FROM daily_impact WHERE deleted_at IS NULL";
        var raw = cmd.ExecuteScalar()?.ToString();
        if (!DateOnly.TryParse(raw, out var last))
        {
            return new HealthCheckResult { Id = "daily_freshness", Title = "Daily Impact freshness", Status = HealthStatus.Warn, Detail = "Daily Impact khali hai — Dashboard se workbook import karein" };
        }

        var staleDays = DateOnly.FromDateTime(DateTime.Today).DayNumber - last.DayNumber;
        return staleDays <= 1
            ? new HealthCheckResult { Id = "daily_freshness", Title = "Daily Impact freshness", Status = HealthStatus.Pass, Detail = $"Aakhri daily {last:dd-MMM-yyyy} — fresh" }
            : new HealthCheckResult
            {
                Id = "daily_freshness", Title = "Daily Impact freshness", Status = HealthStatus.Warn,
                Detail = $"Aakhri daily {last:dd-MMM-yyyy} hai ({staleDays} din purani) — PSO sync chal kar extend kar sakti hai",
                RepairAction = "force_pso_sync", RepairLabel = "Abhi sync karein",
            };
    }

    private static HealthCheckResult CheckDbSize(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT page_count * page_size / 1048576.0 FROM pragma_page_count(), pragma_page_size()";
        var mb = Convert.ToDouble(cmd.ExecuteScalar() ?? 0.0);
        return mb < 50
            ? new HealthCheckResult { Id = "db_size", Title = "Database size", Status = HealthStatus.Pass, Detail = $"{mb:0.0} MB — theek hai" }
            : new HealthCheckResult
            {
                Id = "db_size", Title = "Database size", Status = HealthStatus.Warn,
                Detail = $"{mb:0.0} MB — VACUUM se jagah khali ho sakti hai (safe repair)",
                RepairAction = "vacuum_db", RepairLabel = "VACUUM chalayein",
            };
    }

    private static (string?, string?) ReadSettings(SqliteConnection conn, string key1, string key2)
    {
        var result = new Dictionary<string, string?>();
        foreach (var key in new[] { key1, key2 })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = @k";
            cmd.Parameters.AddWithValue("@k", key);
            var v = cmd.ExecuteScalar()?.ToString();
            result[key] = string.IsNullOrEmpty(v) ? null : v;
        }

        return (result[key1], result[key2]);
    }
}
