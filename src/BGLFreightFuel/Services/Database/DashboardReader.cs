using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BGLFreightFuel.Services.Database;

/// <summary>Dashboard ke liye read-only stats — sab queries background thread par chalti hain.</summary>
public class DashboardStats
{
    public long FreightCount { get; init; }
    public long HsdCount { get; init; }
    public long DailyCount { get; init; }
    public long FlaggedCount { get; init; }
    public string LatestFreight { get; init; } = "—";
    public string LatestHsd { get; init; } = "—";
    public string LastImport { get; init; } = "—";
    public string PsoSyncStatus { get; init; } = "—";

    /// <summary>Freight Recommendation panel ke liye raw numeric values (empty DB par null).</summary>
    public string? LatestFreightDate { get; init; }
    public double? LatestFreightTotal { get; init; }
    public double? LatestFreightMarket { get; init; }
    public double? LatestFreightRetail { get; init; }
    public string? LatestHsdDateRaw { get; init; }
    public double? LatestHsdRateValue { get; init; }

    /// <summary>Latest freight ki asal date — live recommendation baseline ka base HSD isi din ka effective rate hoga.</summary>
    public DateOnly? LatestFreightDateValue { get; init; }
}

public interface IDashboardReader
{
    DashboardStats Read();
}

public class DashboardReader : IDashboardReader
{
    private readonly IDatabaseService _database;

    public DashboardReader(IDatabaseService database)
    {
        _database = database;
    }

    public DashboardStats Read()
    {
        using var conn = _database.CreateConnection();
        conn.Open();

        var freight = LatestRow(conn, "SELECT effective_date, total_freight, new_market, new_retail FROM freight_rates WHERE deleted_at IS NULL ORDER BY effective_date DESC LIMIT 1");
        var hsd = LatestRow(conn, "SELECT start_date, new_rate FROM hsd_rates WHERE deleted_at IS NULL ORDER BY start_date DESC, id DESC LIMIT 1");
        var lastImport = FormatStamp(Text(conn, "SELECT status || ' — ' || COALESCE(finished_at, started_at) FROM import_runs ORDER BY id DESC LIMIT 1"));
        var psoStatus = ReadPsoStatus(conn);

        return new DashboardStats
        {
            FreightCount = Count(conn, "freight_rates"),
            HsdCount = Count(conn, "hsd_rates"),
            DailyCount = Count(conn, "daily_impact"),
            FlaggedCount = Flagged(conn, "hsd_rates") + Flagged(conn, "freight_rates") + Flagged(conn, "daily_impact"),
            LatestFreight = freight is null || ToD(freight[1]) is null ? "—" : $"{AsDate(freight[0])} — Rs {ToD(freight[1])!.Value:N0}/T",
            LatestHsd = hsd is null || ToD(hsd[1]) is null ? "—" : $"{AsDate(hsd[0])} — Rs {ToD(hsd[1])!.Value:N2}/L",
            LastImport = lastImport,
            PsoSyncStatus = psoStatus,
            LatestFreightDate = freight is null ? null : AsDate(freight[0]),
            LatestFreightTotal = ToD(freight is null ? null : freight[1]),
            LatestFreightMarket = ToD(freight is null ? null : freight[2]),
            LatestFreightRetail = ToD(freight is null ? null : freight[3]),
            LatestHsdDateRaw = hsd is null ? null : AsDate(hsd[0]),
            LatestHsdRateValue = ToD(hsd is null ? null : hsd[1]),
            LatestFreightDateValue = ParseDateOnly(freight is null ? null : freight[0]),
        };
    }

    private static object?[]? LatestRow(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var values = new object?[reader.FieldCount];
        reader.GetValues(values);
        return values;
    }

    /// <summary>Security: sirf in tables par dynamic SQL allowed — koi aur naam ArgumentException deta hai.</summary>
    private static readonly HashSet<string> AllowedTables = new(StringComparer.Ordinal)
        { "freight_rates", "hsd_rates", "daily_impact" };

    private static long Count(SqliteConnection conn, string table)
    {
        if (!AllowedTables.Contains(table))
        {
            throw new ArgumentException($"Unexpected table name: {table}", nameof(table));
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE deleted_at IS NULL";
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static long Flagged(SqliteConnection conn, string table)
    {
        if (!AllowedTables.Contains(table))
        {
            throw new ArgumentException($"Unexpected table name: {table}", nameof(table));
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE data_flag <> ''";
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static string Text(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? "—" : result.ToString() ?? "—";
    }

    /// <summary>Raw ISO timestamp ko insani format me: "31-Oct-2026 05:44".</summary>
    private static string FormatStamp(string raw)
    {
        var idx = raw.LastIndexOf(" — ", StringComparison.Ordinal);
        var stamp = idx >= 0 ? raw[(idx + 3)..] : raw;
        if (DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
        {
            var prefix = idx >= 0 ? raw[..(idx + 3)] : "";
            return prefix + dt.ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        return raw;
    }

    /// <summary>PSO auto-sync heartbeat (app_settings) — Dashboard par background service ki status.</summary>
    private static string ReadPsoStatus(SqliteConnection conn)
    {
        string? at = null, result = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM app_settings WHERE key IN ('pso_last_sync_at','pso_last_sync_result')";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var k = r.GetValue(0)?.ToString();
                var v = r.GetValue(1)?.ToString();
                if (k == "pso_last_sync_at") at = v;
                if (k == "pso_last_sync_result") result = v;
            }
        }

        if (string.IsNullOrEmpty(at)) return "PSO sync: abhi tak nahi chali";
        if (!DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)) return "PSO sync: ?";
        var age = DateTime.UtcNow - dt;
        var ago = age.TotalMinutes < 90 ? $"{(int)age.TotalMinutes} min pehle" : $"{age.TotalHours:0.0} ghante pehle";
        var state = result is not null && result.StartsWith("FAIL", StringComparison.Ordinal) ? "FAIL" : "OK";
        var shortResult = result is null ? "" : (result.Length > 90 ? result[..90] : result);
        return $"PSO sync {state} ({ago}) — {shortResult}";
    }

    private static double? ToD(object? value) => value switch
    {
        null or DBNull => null,
        double d => double.IsFinite(d) ? d : null,
        long l => Convert.ToDouble(l),
        _ => double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
    };

    private static DateOnly? ParseDateOnly(object? value) =>
        value is null or DBNull ? null
        : DateOnly.TryParse(value.ToString(), CultureInfo.InvariantCulture, out var d) ? d : null;

    private static string AsDate(object? value) => value switch
    {
        DateTime dt => dt.ToString("dd-MMM-yyyy"),
        string s when DateTime.TryParse(s, out var parsed) => parsed.ToString("dd-MMM-yyyy"),
        string s => s,
        _ => value?.ToString() ?? "—",
    };
}
