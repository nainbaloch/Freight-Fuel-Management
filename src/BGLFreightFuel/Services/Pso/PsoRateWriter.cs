using System.Globalization;
using Microsoft.Data.Sqlite;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;

namespace BGLFreightFuel.Services.Pso;

public class PsoSyncResult
{
    public int HsdRowsAdded { get; init; }
    public int DailyRowsAppended { get; init; }
    public int SkippedBackdated { get; init; }
    public int SkippedMismatch { get; init; }
    public int SkippedSanity { get; init; }
    public string LatestEffectiveDate { get; init; } = "";
    public double? LatestRate { get; init; }
}

public interface IPsoRateWriter
{
    /// <summary>
    /// Python write_pso_update_safe() ka DB port — business rules identical:
    /// - same-date par same rate → skip; MUKHTALIF rate → skip + audit entry (silent correction KABHI nahi)
    /// - backdated rate → skip + audit entry (history me backfill KABHI nahi)
    /// - naya rate → append-only HSD row (start=end=eff, old=pichhla new) + pichhli row ka end = eff−1
    /// - Daily Impact auto-extend: aakhri date se aaj tak carry-forward diesel + per-freight-period settings
    /// </summary>
    PsoSyncResult ApplyPsoRates(IReadOnlyList<PsoRate> rates);
}

public class PsoRateWriter : IPsoRateWriter
{
    private readonly IDatabaseService _database;
    private readonly IFreightCalculator _calculator;
    private readonly IErrorLogService _errorLog;

    public const string SourceSheet = "PSO";
    public const string SourceUrl = "https://psopk.com/fuel-prices/pol/archives";

    /// <summary>Security sanity: naya rate pichhle latest se is fraction se zyada alag ho to reject (0.15 = 15%).</summary>
    public const double MaxRateJumpFraction = 0.15;

    /// <summary>Security sanity: effective date aaj se is se zyada din aage ho to reject.</summary>
    public const int FutureDateLimitDays = 1;

    public PsoRateWriter(IDatabaseService database, IFreightCalculator calculator, IErrorLogService errorLog)
    {
        _database = database;
        _calculator = calculator;
        _errorLog = errorLog;
    }

    public PsoSyncResult ApplyPsoRates(IReadOnlyList<PsoRate> rates)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        using var conn = _database.CreateConnection();
        conn.Open();

        // Existing HSD entries: start_date → new_rate (rate effective from that start date)
        var entries = new SortedDictionary<DateOnly, double>();
        var rowIds = new Dictionary<DateOnly, long>(); // start_date → row id (end update ke liye)
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, start_date, new_rate FROM hsd_rates WHERE deleted_at IS NULL AND new_rate IS NOT NULL ORDER BY start_date";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!DateOnly.TryParse(r.GetValue(1)?.ToString(), out var start)) continue;
                if (r.GetValue(2) is not double rate || rate <= 0) continue;
                entries[start] = rate;
                rowIds[start] = (long)r.GetValue(0);
            }
        }

        if (entries.Count == 0)
        {
            throw new InvalidOperationException("No historical HSD rates in database — pehle approved workbook import karein");
        }

        var added = 0;
        var skippedBackdated = 0;
        var skippedMismatch = 0;
        var skippedSanity = 0;
        DateOnly mostRecent = entries.Keys.Max();

        using (var tx = conn.BeginTransaction())
        {
            foreach (var rate in rates.OrderBy(r => r.EffectiveFrom))
            {
                var eff = rate.EffectiveFrom;

                if (entries.TryGetValue(eff, out var existing))
                {
                    if (Math.Abs(existing - rate.Rate) > 0.001)
                    {
                        // Python: "Official rate differs from existing history; manual review required"
                        skippedMismatch++;
                        WriteAudit(conn, tx, "ERROR", $"PSO rate mismatch on {eff:yyyy-MM-dd}: archive {rate.Rate} vs DB {existing} — manual review, DB untouched");
                        continue;
                    }

                    continue; // same rate — nothing to do
                }

                if (eff < mostRecent)
                {
                    // Python: "Missing backdated rate; manual review required" — history me backfill nahi
                    skippedBackdated++;
                    WriteAudit(conn, tx, "ERROR", $"PSO backdated rate skipped ({eff:yyyy-MM-dd} < latest {mostRecent:yyyy-MM-dd}) — manual review");
                    continue;
                }

                var prevRate = entries[mostRecent];

                // Security sanity: >15% jump reject — tampered/wrong page freight recommendations badal sakti thi
                if (prevRate > 0 && Math.Abs(rate.Rate - prevRate) / prevRate > MaxRateJumpFraction)
                {
                    skippedSanity++;
                    WriteAudit(conn, tx, "ERROR",
                        $"PSO rate jump > {MaxRateJumpFraction:P0} rejected ({eff:yyyy-MM-dd} = {rate.Rate} vs latest {prevRate}) — manual review required, DB untouched");
                    continue;
                }

                // Security sanity: future-dated (> kal) reject
                if (eff > today.AddDays(FutureDateLimitDays))
                {
                    skippedSanity++;
                    WriteAudit(conn, tx, "ERROR",
                        $"PSO future-dated rate rejected ({eff:yyyy-MM-dd} > {today.AddDays(FutureDateLimitDays):yyyy-MM-dd}) — manual review required, DB untouched");
                    continue;
                }

                // Pichhli (latest) row ka end = eff − 1
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE hsd_rates SET end_date = @e, updated_at = @now, version = version + 1 WHERE id = @id";
                    cmd.Parameters.AddWithValue("@e", eff.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@id", rowIds[mostRecent]);
                    cmd.ExecuteNonQuery();
                }

                // Naya append-only HSD row
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO hsd_rates
                            (start_date, end_date, old_rate, new_rate, inc, pct, remarks, data_flag,
                             created_at, updated_at, source_sheet, source_url)
                        VALUES (@s, @e, @o, @n, @inc, @pct, @rem, '', @now, @now, 'PSO', @url)
                        """;
                    cmd.Parameters.AddWithValue("@s", eff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@e", eff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@o", prevRate);
                    cmd.Parameters.AddWithValue("@n", rate.Rate);
                    cmd.Parameters.AddWithValue("@inc", rate.Rate - prevRate);
                    cmd.Parameters.AddWithValue("@pct", prevRate != 0 ? (rate.Rate - prevRate) / prevRate : 0);
                    cmd.Parameters.AddWithValue("@rem", $"PSO POL Archive | {SourceUrl}");
                    cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@url", SourceUrl);
                    cmd.ExecuteNonQuery();
                }

                long newRowId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT last_insert_rowid()";
                    newRowId = (long)cmd.ExecuteScalar()!;
                }

                entries[eff] = rate.Rate;
                rowIds[eff] = newRowId;
                mostRecent = eff;
                added++;
            }

            // Daily Impact auto-extend (Python: aakhri date se aaj tak)
            var dailyAppended = ExtendDailyImpact(conn, tx, entries, today);

            // app_settings: latest effective diesel (Python Automation Settings B11/B12 ka barabar)
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO app_settings (key, value) VALUES ('latest_effective_diesel_date', @d)
                    ON CONFLICT(key) DO UPDATE SET value = @d;
                    INSERT INTO app_settings (key, value) VALUES ('latest_diesel_rate', @r)
                    ON CONFLICT(key) DO UPDATE SET value = @r;
                    """;
                cmd.Parameters.AddWithValue("@d", mostRecent.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@r", entries[mostRecent].ToString(CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            WriteAudit(conn, tx, "INFO", $"PSO auto-sync: {added} HSD rows added, {dailyAppended} daily rows, {skippedBackdated} backdated skipped, {skippedMismatch} mismatch skipped, {skippedSanity} sanity rejected; latest {mostRecent:yyyy-MM-dd} = {entries[mostRecent]}");

            tx.Commit();

            return new PsoSyncResult
            {
                HsdRowsAdded = added,
                DailyRowsAppended = dailyAppended,
                    SkippedBackdated = skippedBackdated,
                    SkippedMismatch = skippedMismatch,
                    SkippedSanity = skippedSanity,
                LatestEffectiveDate = mostRecent.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                LatestRate = entries[mostRecent],
            };
        }
    }

    /// <summary>Daily Impact aaj tak auto-extend — carry-forward diesel + latest freight-period settings.</summary>
    private int ExtendDailyImpact(SqliteConnection conn, SqliteTransaction tx, SortedDictionary<DateOnly, double> entries, DateOnly today)
    {
        // Freight periods: effective_date → (total, new_market, new_retail)
        var freight = new List<(DateOnly Start, double Total, double? NewMarket, double? NewRetail)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT effective_date, total_freight, new_market, new_retail FROM freight_rates WHERE deleted_at IS NULL AND total_freight IS NOT NULL ORDER BY effective_date";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!DateOnly.TryParse(r.GetValue(0)?.ToString(), out var start)) continue;
                freight.Add((start, Convert.ToDouble(r.GetValue(1)),
                    r.IsDBNull(2) ? null : Convert.ToDouble(r.GetValue(2)),
                    r.IsDBNull(3) ? null : Convert.ToDouble(r.GetValue(3))));
            }
        }

        if (freight.Count == 0)
        {
            return 0; // freight history nahi — daily extend nahi (invent nahi karte)
        }

        // Aakhri daily date
        var lastDaily = DateOnly.MinValue;
        var existingDays = new HashSet<DateOnly>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT impact_date FROM daily_impact WHERE deleted_at IS NULL";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (DateOnly.TryParse(r.GetValue(0)?.ToString(), out var d))
                {
                    existingDays.Add(d);
                    if (d > lastDaily) lastDaily = d;
                }
            }
        }

        var nextDay = lastDaily == DateOnly.MinValue ? entries.Keys.Min() : lastDaily.AddDays(1);
        var appended = 0;
        var baseSettings = CalculationSettings.ApprovedDefaults;

        while (nextDay <= today)
        {
            var rateDates = entries.Keys.Where(d => d <= nextDay).ToList();
            if (rateDates.Count == 0) break;
            var diesel = entries[rateDates.Max()];

            var covering = freight.Where(f => f.Start <= nextDay).ToList();
            if (covering.Count == 0) break;
            var frow = covering.MaxBy(f => f.Start);

            var settings = new CalculationSettings
            {
                CurrentTotal = frow.Total,
                MarketRate = frow.NewMarket ?? baseSettings.MarketRate,
                RetailRate = frow.NewRetail ?? baseSettings.RetailRate,
            };
            var calc = _calculator.CalculateRecommendation(diesel, settings);

            if (!existingDays.Contains(nextDay))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO daily_impact
                        (impact_date, diesel_rate, current_rate, market_change_pct, market_impact_pct,
                         calculated_market, cumulative_change_pct, retail_impact_pct, calculated_retail,
                         recommended, impact, source_url, status, created_at, updated_at)
                    VALUES (@d, @diesel, @current, @mchg, @mimp, @mkt, @cchg, @rimp, @ret, @rec, @imp, @url, @status, @now, @now)
                    """;
                cmd.Parameters.AddWithValue("@d", nextDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@diesel", diesel);
                cmd.Parameters.AddWithValue("@current", settings.CurrentTotal);
                cmd.Parameters.AddWithValue("@mchg", calc.MarketChangePct);
                cmd.Parameters.AddWithValue("@mimp", calc.MarketImpactPct);
                cmd.Parameters.AddWithValue("@mkt", (double)calc.CalculatedMarket);
                cmd.Parameters.AddWithValue("@cchg", calc.CumulativeChangePct);
                cmd.Parameters.AddWithValue("@rimp", calc.RetailImpactPct);
                cmd.Parameters.AddWithValue("@ret", (double)calc.CalculatedRetail);
                cmd.Parameters.AddWithValue("@rec", (double)calc.Recommended);
                cmd.Parameters.AddWithValue("@imp", calc.Impact);
                cmd.Parameters.AddWithValue("@url", SourceUrl);
                cmd.Parameters.AddWithValue("@status", entries.ContainsKey(nextDay) ? "PSO effective rate" : "Carry-forward from last PSO effective rate");
                cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
                appended++;
            }

            nextDay = nextDay.AddDays(1);
        }

        return appended;
    }

    private static void WriteAudit(SqliteConnection conn, SqliteTransaction tx, string level, string message)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO audit_log (ts, category, level, message, detail) VALUES (@ts, 'pso_sync', @lvl, @msg, '')";
        cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@lvl", level);
        cmd.Parameters.AddWithValue("@msg", message);
        cmd.ExecuteNonQuery();
    }
}
