using System.Globalization;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Web tool "BGL Freight Rate Control" (approved zip) ke DB-backed port ke tests:
/// FreightAuditReader (chain old, legacy basis, trail), AuditEngine (status rules),
/// CalculatorEntryWriter (append-only save + upsert + soft-delete).
/// Temp DBs par — real app data touch nahi hota.
/// </summary>
public class WebToolReplicaTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public WebToolReplicaTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_webtool_test_{Guid.NewGuid():N}.sqlite3");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); }
        catch (IOException) { /* best effort */ }
    }

    private void SeedFreight(string date, double total, string remarks = "announcement")
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO freight_rates (effective_date, total_freight, remarks, hsd_basis_status, created_at, updated_at)
            VALUES (@d, @t, @r, 'BASIS PENDING', @now, @now)
            """;
        cmd.Parameters.AddWithValue("@d", date);
        cmd.Parameters.AddWithValue("@t", total);
        cmd.Parameters.AddWithValue("@r", remarks);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private void SeedHsd(string start, string end, double oldRate, double newRate)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, inc, pct, created_at, updated_at)
            VALUES (@s, @e, @o, @n, @n - @o, CASE WHEN @o = 0 THEN 0 ELSE (@n - @o) / @o END, @now, @now)
            """;
        cmd.Parameters.AddWithValue("@s", start);
        cmd.Parameters.AddWithValue("@e", end);
        cmd.Parameters.AddWithValue("@o", oldRate);
        cmd.Parameters.AddWithValue("@n", newRate);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    // =====================================================================
    // FreightAuditReader — chain old, legacy basis, trail
    // =====================================================================

    [Fact]
    public void Reader_Resolves_Legacy_Basis_And_Chain_Old_Freight()
    {
        // 19-Jul-2026 (3,568) — web legacy basis map wali approved revision
        SeedFreight("2026-06-21", 3435);
        SeedFreight("2026-07-19", 3568);
        SeedHsd("2026-07-18", "2026-07-21", 323.30, 354.35);

        var snapshot = new FreightAuditReader(_db).Read();

        var jun = snapshot.Freight.Single(f => f.Date == new DateOnly(2026, 6, 21));
        jun.OldFreight.Should().BeNull("pehli revision ka old freight chain me nahi hota");

        var jul = snapshot.Freight.Single(f => f.Date == new DateOnly(2026, 7, 19));
        jul.OldFreight.Should().Be(3435, "old combined freight = previous revision ka total (chain)");
        jul.Basis.Should().NotBeNull("19-Jul approved legacy basis map me hai (management supplied)");
        jul.Basis!.OldHsd.Should().Be(323.30);
        jul.Basis.NewHsd.Should().Be(354.35);
        jul.Basis.Pct.Should().Be(9.6, "web basis{} map ka exact pct (9.6)");
        jul.Basis.Source.Should().Be("Management supplied");
    }

    [Fact]
    public void Reader_Marks_Rows_Without_Basis_As_Pending()
    {
        SeedFreight("2026-09-14", 3703);
        SeedHsd("2026-09-12", "2026-09-14", 398.04, 403.32);

        var snapshot = new FreightAuditReader(_db).Read();

        snapshot.Freight.Single().Basis.Should().BeNull("14-Sep ki basis supply nahi hui — Basis Pending");
        // Trail baseline: basis nahi → hsdAsOf fallback (latest HSD ending on/before 14-Sep = 403.32)
        snapshot.BaselineHsdRef.Should().Be(403.32);
        snapshot.BaselineFreight.Should().Be(3703);
    }

    [Fact]
    public void Reader_Trail_Projections_Match_Web_Formula()
    {
        SeedFreight("2026-09-14", 3703);
        SeedHsd("2026-09-12", "2026-09-14", 398.04, 403.32);
        SeedHsd("2026-09-15", "2026-09-15", 403.32, 409.42);

        var snapshot = new FreightAuditReader(_db).Read(50);

        snapshot.Trail.Should().HaveCount(1, "sirf 15-Sep row baseline (14-Sep) ke baad end hoti hai");
        var row = snapshot.Trail[0];
        row.CurrentHsd.Should().Be(409.42);
        var expectedRec = 3703.0 * (1 + (409.42 - 403.32) / 403.32 * 100.0 * 0.5 / 100.0);
        row.Recommended.Should().BeApproximately(expectedRec, 0.01, "web computeRecommendationTrail formula");
        snapshot.RecommendedFreight.Should().BeApproximately(expectedRec, 0.01);
        snapshot.AdjustmentVsCurrent.Should().BeApproximately(expectedRec - 3703, 0.01);
    }

    [Fact]
    public void LookupHsd_Uses_Exact_StartEnd_Match_Only()
    {
        SeedHsd("2026-09-12", "2026-09-14", 398.04, 403.32);
        var reader = new FreightAuditReader(_db);

        reader.LookupHsd(new DateOnly(2026, 9, 12)).Should().Be(398.04,
            "start date exact match → old HSD (web x[0]===date → x[2])");
        reader.LookupHsd(new DateOnly(2026, 9, 14)).Should().Be(403.32,
            "end date exact match → current HSD (BUSINESS_RULES §6)");
        reader.LookupHsd(new DateOnly(2026, 9, 13)).Should().BeNull(
            "na start na end exact match → koi rate invent nahi hota");
    }

    // =====================================================================
    // AuditEngine — web status() thresholds
    // =====================================================================

    [Theory]
    [InlineData(4.0, 4.3, "Aligned")]          // 0.3pp within tolerance
    [InlineData(4.0, 4.5, "Aligned")]          // exactly 0.5pp boundary
    [InlineData(4.6, 4.0, "Over Adjusted")]    // 0.6pp, actual ka magnitude bada
    [InlineData(4.0, 3.0, "Over Adjusted")]    // 1.0pp, actual bada (same direction)
    [InlineData(3.0, 4.0, "Under Adjusted")]   // actual chhota
    [InlineData(2.0, -2.0, "Direction Mismatch")] // opposite signs, both > 0.01
    public void Classify_Matches_Web_Status_Rules(double actualPct, double expectedPct, string expected) =>
        AuditEngine.Classify(actualPct, expectedPct).Should().Be(expected);

    [Fact]
    public void Build_Computes_Expected_Values_With_Rounded_Basis_Pct()
    {
        var item = new FreightAuditItem
        {
            Date = new DateOnly(2026, 7, 19),
            OldFreight = 3435,
            NewFreight = 3568,
            Basis = new FreightBasis
            {
                OldDate = new(2026, 7, 18), NewDate = new(2026, 7, 21),
                OldHsd = 323.30, NewHsd = 354.35,
                Pct = 9.6, Label = "18-Jul-26 → 21-Jul-26", Source = "Management supplied",
            },
        };

        var row = AuditEngine.Build(item, 50);

        row.HsdPct.Should().Be(9.6);
        row.ExpectedPct.Should().Be(4.8, "hp × impact = 9.6 × 50%");
        row.ExpectedIncDec.Should().BeApproximately(3435 * 4.8 / 100.0, 0.001);
        row.ExpectedNewFreight.Should().BeApproximately(3435 + 3435 * 4.8 / 100.0, 0.001);
        row.ActualIncDec.Should().Be(133);
        row.Status.Should().Be("Under Adjusted",
            "dono positive (same direction), |3.87-4.8|=0.93pp > 0.5 tolerance; |actual 133| < |expected 164.88| → Under Adjusted");
    }

    // =====================================================================
    // CalculatorEntryWriter — append + upsert + soft-delete
    // =====================================================================

    [Fact]
    public void Save_Appends_Freight_With_Basis_And_Hsd_Row()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogWt());
        var entry = new CalculatorEntry
        {
            EffectiveDate = new(2026, 10, 1),
            OldDate = new(2026, 9, 30), NewDate = new(2026, 10, 1),
            OldHsd = 404.97, NewHsd = 408.53,
            OldFreight = 3703, ActualFreight = 3720, ImpactPct = 50,
        };

        var message = writer.Save(entry);

        message.Should().Contain("Saved ✓");
        using var conn = _db.CreateConnection();
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM freight_rates WHERE effective_date = '2026-10-01' AND deleted_at IS NULL";
            ((long)(cmd.ExecuteScalar() ?? 0L)).Should().Be(1);
            cmd.CommandText = "SELECT hsd_basis_status, hsd_basis_old_rate, source_sheet FROM freight_rates WHERE effective_date = '2026-10-01'";
            using var r = cmd.ExecuteReader();
            r.Read();
            r.GetString(0).Should().Be("CONFIRMED", "basis freight row ke sath travel karti hai");
            r.GetDouble(1).Should().Be(404.97);
            r.GetString(2).Should().Be("Calculator");
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM hsd_rates WHERE source_sheet = 'Calculator' AND remarks = 'From Calculator'";
            ((long)(cmd.ExecuteScalar() ?? 0L)).Should().Be(1, "HSD row hamesha brand-new append hoti hai");
        }
    }

    [Fact]
    public void Save_On_Same_Effective_Date_Upserts_Instead_Of_Duplicating()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogWt());
        var entry = new CalculatorEntry
        {
            EffectiveDate = new(2026, 10, 1),
            OldDate = new(2026, 9, 30), NewDate = new(2026, 10, 1),
            OldHsd = 404.97, NewHsd = 408.53, OldFreight = 3703, ActualFreight = 3720,
        };
        writer.Save(entry);
        writer.Save(new CalculatorEntry
        {
            EffectiveDate = entry.EffectiveDate,
            OldDate = entry.OldDate, NewDate = entry.NewDate,
            OldHsd = entry.OldHsd, NewHsd = entry.NewHsd,
            OldFreight = entry.OldFreight, ActualFreight = 3725, // same date → approved upsert rule
        });

        using var conn = _db.CreateConnection();
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), (SELECT total_freight FROM freight_rates WHERE effective_date = '2026-10-01' AND deleted_at IS NULL) FROM freight_rates WHERE effective_date = '2026-10-01' AND deleted_at IS NULL";
            using var r = cmd.ExecuteReader();
            r.Read();
            r.GetInt64(0).Should().Be(1, "same effective date duplicate nahi banta (BUSINESS_RULES §19)");
            r.GetDouble(1).Should().Be(3725, "existing row update hoti hai (upsert)");
        }

        using (var cmd = conn.CreateCommand())
        {
            // HSD rows append-only — dono saves ki HSD rows maujood
            cmd.CommandText = "SELECT COUNT(*) FROM hsd_rates WHERE source_sheet = 'Calculator'";
            ((long)(cmd.ExecuteScalar() ?? 0L)).Should().Be(2);
        }
    }

    [Fact]
    public void DeleteFreight_Soft_Deletes_Row_With_Basis()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogWt());
        writer.Save(new CalculatorEntry
        {
            EffectiveDate = new(2026, 10, 1),
            OldDate = new(2026, 9, 30), NewDate = new(2026, 10, 1),
            OldHsd = 404.97, NewHsd = 408.53, OldFreight = 3703, ActualFreight = 3720,
        });

        writer.DeleteFreight(new DateOnly(2026, 10, 1));

        var snapshot = new FreightAuditReader(_db).Read();
        snapshot.Freight.Should().BeEmpty("soft-deleted row reader me nahi aati — basis bhi us ke sath gayi");
    }

    [Fact]
    public void AddManualHsd_Appends_Row_With_Computed_Diff()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogWt());

        writer.AddManualHsd(new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 3), 400.35, 399.34);

        var snapshot = new FreightAuditReader(_db).Read();
        snapshot.Hsd.Should().HaveCount(1);
        var row = snapshot.Hsd[0];
        row.Diff.Should().Be(-1.01);
        row.Pct.Should().BeApproximately((399.34 - 400.35) / 400.35 * 100.0, 0.0001);
    }

    private class FakeErrorLogWt : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "fake_error_log_wt.txt");
        public List<string> Entries { get; } = new();
        public void Critical(string operation, Exception exception) => Entries.Add($"CRITICAL {operation}: {exception.Message}");
        public void Error(string operation, Exception exception) => Entries.Add($"ERROR {operation}: {exception.Message}");
        public void Info(string operation, string message) => Entries.Add($"INFO {operation}: {message}");
    }
}
