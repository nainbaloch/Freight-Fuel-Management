using System.Globalization;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Navigation;
using BGLFreightFuel.Services.Pso;
using BGLFreightFuel.ViewModels;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// PSO auto-sync tests — Python write_pso_update_safe() ke business rules ka DB port:
/// append-only, backdated reject, mismatch reject (silent correction kabhi nahi),
/// Daily Impact auto-extend, aur Calculator ↔ Fuel menu date linking (EffectiveRateOn).
/// </summary>
public class PsoSyncTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public PsoSyncTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_pso_test_{Guid.NewGuid():N}.sqlite3");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); }
        catch (IOException) { /* best effort */ }
    }

    private void SeedHsd(string start, string end, double oldRate, double newRate)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, created_at, updated_at)
            VALUES (@s, @e, @o, @n, @now, @now)
            """;
        cmd.Parameters.AddWithValue("@s", start);
        cmd.Parameters.AddWithValue("@e", end);
        cmd.Parameters.AddWithValue("@o", oldRate);
        cmd.Parameters.AddWithValue("@n", newRate);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private void SeedFreight(string date, double total, double? newMarket = null, double? newRetail = null)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO freight_rates (effective_date, total_freight, new_market, new_retail, remarks, hsd_basis_status, created_at, updated_at)
            VALUES (@d, @t, @m, @r, 'announcement', 'BASIS PENDING', @now, @now)
            """;
        cmd.Parameters.AddWithValue("@d", date);
        cmd.Parameters.AddWithValue("@t", total);
        cmd.Parameters.AddWithValue("@m", newMarket.HasValue ? newMarket.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@r", newRetail.HasValue ? newRetail.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    // ================= Scraper (pure parse — network nahi) =================

    [Fact]
    public void ExtractRates_Parses_HiCetane_Diesel_Blocks()
    {
        var html = """
            <html><body>
            <div>Effective From: October 21, 2026</div>
            <table><tr><td>HI-CETANE DIESEL EURO 5</td><td>Rs. 389.80/Ltr</td></tr></table>
            <div>Effective From: October 24, 2026</div>
            <table><tr><td>HI-CETANE DIESEL EURO 5</td><td>Rs. 393.66/Ltr</td></tr></table>
            <div>Effective From: October 27, 2026</div>
            <table><tr><td>PETROL</td><td>Rs. 265.00/Ltr</td></tr></table>
            </body></html>
            """;

        var rates = PsoScraper.ExtractRates(html);

        rates.Should().HaveCount(2, "PETROL block me HI-CETANE nahi — skip");
        rates[0].EffectiveFrom.Should().Be(new DateOnly(2026, 10, 21));
        rates[0].Rate.Should().Be(389.80);
        rates[1].EffectiveFrom.Should().Be(new DateOnly(2026, 10, 24));
        rates[1].Rate.Should().Be(393.66);
    }

    [Fact]
    public void ExtractRates_Rejects_Out_Of_Range_And_Bad_Dates()
    {
        var html = """
            <html><body>
            <div>Effective From: October 01, 2026</div><td>HI-CETANE DIESEL EURO 5 Rs. 50/Ltr</td>
            <div>Effective From: October 02, 2026</div><td>HI-CETANE DIESEL EURO 5 Rs. 9000/Ltr</td>
            <div>Effective From: Garbage Date</div><td>HI-CETANE DIESEL EURO 5 Rs. 400/Ltr</td>
            </body></html>
            """;

        var rates = PsoScraper.ExtractRates(html);

        rates.Should().BeEmpty("100..1000 validation + date validation dono lagti hain");
    }

    [Fact]
    public void ExtractRates_Parses_Hyphen_Date_Format()
    {
        var html = "<td>Effective From: 21-Oct-2026</td><td>HI-CETANE DIESEL EURO 5 Rs. 389.8/Ltr</td>";

        var rates = PsoScraper.ExtractRates(html);

        rates.Should().HaveCount(1);
        rates[0].EffectiveFrom.Should().Be(new DateOnly(2026, 10, 21));
        rates[0].Rate.Should().Be(389.8);
    }

    // ================= Rate writer (Python business rules) =================

    [Fact]
    public void ApplyPsoRates_Appends_New_Rate_And_Closes_Previous_Row()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        SeedFreight("2026-09-14", 3703, 3128, 575);
        var writer = new PsoRateWriter(_db, new FreightCalculator(), new FakeErrorLogPso());

        var result = writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = new(2026, 10, 24), Rate = 393.66 },
        });

        result.HsdRowsAdded.Should().Be(1);
        result.SkippedBackdated.Should().Be(0);
        using var conn = _db.CreateConnection();
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            // Pichhli row ka end 23-Oct ho gaya
            cmd.CommandText = "SELECT end_date FROM hsd_rates WHERE start_date = '2026-10-21'";
            cmd.ExecuteScalar()!.ToString().Should().Be("2026-10-23");
            // Nayi append-only row: start=end=24-Oct, old=389.80, new=393.66, PSO source
            cmd.CommandText = "SELECT old_rate, new_rate, source_sheet, remarks FROM hsd_rates WHERE start_date = '2026-10-24'";
            using var r = cmd.ExecuteReader();
            r.Read();
            r.GetDouble(0).Should().Be(389.80);
            r.GetDouble(1).Should().Be(393.66);
            r.GetString(2).Should().Be("PSO");
            r.GetString(3).Should().Contain("psopk.com");
        }
        result.LatestRate.Should().Be(393.66);
    }

    [Fact]
    public void ApplyPsoRates_Rejects_Backdated_And_Mismatch_Without_Silent_Changes()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        SeedFreight("2026-09-14", 3703, 3128, 575);
        var errorLog = new FakeErrorLogPso();
        var writer = new PsoRateWriter(_db, new FreightCalculator(), errorLog);

        var result = writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = new(2026, 10, 10), Rate = 380.00 },  // backdated
            new() { EffectiveFrom = new(2026, 10, 21), Rate = 999.99 },  // mismatch (same date, different rate)
            new() { EffectiveFrom = new(2026, 10, 24), Rate = 393.66 },  // valid naya
        });

        result.SkippedBackdated.Should().Be(1);
        result.SkippedMismatch.Should().Be(1);
        result.HsdRowsAdded.Should().Be(1);
        // 10-Oct par koi row NAHI bani (silent backfill nahi)
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM hsd_rates WHERE start_date = '2026-10-10'";
        ((long)(cmd.ExecuteScalar() ?? 0L)).Should().Be(0);
        // 21-Oct ki DB value 389.80 hi rahi (silent correction nahi)
        cmd.CommandText = "SELECT new_rate FROM hsd_rates WHERE start_date = '2026-10-21'";
        cmd.ExecuteScalar()!.ToString().Should().StartWith("389.8");
    }

    [Fact]
    public void ApplyPsoRates_Extends_Daily_Impact_To_Today()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        SeedFreight("2026-09-14", 3703, 3128, 575);
        var writer = new PsoRateWriter(_db, new FreightCalculator(), new FakeErrorLogPso());

        writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = new(2026, 10, 24), Rate = 393.66 },
        });

        var today = DateOnly.FromDateTime(DateTime.Today);
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        // Daily Impact aaj tak extend hui: 22-Oct se aaj tak rows
        cmd.CommandText = "SELECT COUNT(*) FROM daily_impact WHERE impact_date >= '2026-10-22' AND impact_date <= @t";
        cmd.Parameters.AddWithValue("@t", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var count = (long)(cmd.ExecuteScalar() ?? 0L);
        count.Should().BeGreaterThan(0, "daily impact aaj tak auto-extend hoti hai");
        // 24-Oct (naya PSO rate wala din): diesel 393.66, status PSO effective rate
        cmd.CommandText = "SELECT diesel_rate, status, recommended FROM daily_impact WHERE impact_date = '2026-10-24'";
        using var r = cmd.ExecuteReader();
        r.Read();
        r.GetDouble(0).Should().Be(393.66);
        r.GetString(1).Should().Be("PSO effective rate");
        r.GetDouble(2).Should().Be(3727, "engine se rounded recommendation (393.66 → 3727)");
    }

    // ================= Calculator ↔ Fuel menu link =================

    [Fact]
    public void EffectiveRateOn_Covers_Periods_And_Carries_Forward()
    {
        SeedHsd("2026-10-20", "2026-10-21", 396.96, 389.80);
        SeedHsd("2026-10-24", "2026-10-24", 389.80, 393.66); // 22–23-Oct gap
        var reader = new FreightAuditReader(_db);

        reader.EffectiveRateOn(new DateOnly(2026, 10, 21)).Should().Be(389.80, "covering period ka new rate");
        reader.EffectiveRateOn(new DateOnly(2026, 10, 23)).Should().Be(389.80, "gap din → carry-forward");
        reader.EffectiveRateOn(new DateOnly(2026, 10, 24)).Should().Be(393.66, "naya rate us din se effective");
        reader.EffectiveRateOn(new DateOnly(2026, 10, 19)).Should().BeNull("pehli period se pehle — koi rate invent nahi");
    }

    [Fact]
    public async Task Calculator_Auto_Fills_Both_Dates_From_Fuel_History()
    {
        SeedHsd("2026-10-20", "2026-10-20", 396.96, 391.75);
        SeedHsd("2026-10-21", "2026-10-21", 391.75, 389.80);
        SeedHsd("2026-10-22", "2026-10-22", 389.80, 390.11);
        var vm = new CalculatorViewModel(
            new FreightAuditReader(_db),
            new CalculatorEntryWriter(_db, new FakeErrorLogPso()),
            new FakeErrorLogPso(),
            new CalculatorDraftHolder());

        vm.NewDate = new DateTime(2026, 10, 22); // current date → us din ka rate
        vm.OldDate = new DateTime(2026, 10, 21); // old date → pichhle din (20-Oct) ka rate

        vm.CurrentHsd.Should().Be("390.11", "selected current date ka effective rate");
        vm.OldHsd.Should().Be("391.75", "old date se ek din pehle ka rate (rate before change)");
    }

    [Fact]
    public void AddFreightRate_Inserts_With_Auto_Total_And_Rejects_Duplicate()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogPso());

        writer.AddFreightRate(new DateOnly(2026, 11, 2), 3200, 575, "new announcement");

        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT new_market, new_retail, total_freight, source_sheet FROM freight_rates WHERE effective_date = '2026-11-02'";
        using var r = cmd.ExecuteReader();
        r.Read();
        r.GetDouble(0).Should().Be(3200);
        r.GetDouble(1).Should().Be(575);
        r.GetDouble(2).Should().Be(3775, "total = market + retail (workbook M column jaisa)");
        r.GetString(3).Should().Be("Manual");

        // duplicate reject — friendly message
        var act = () => writer.AddFreightRate(new DateOnly(2026, 11, 2), 3300, 575, "dupe");
        act.Should().Throw<InvalidOperationException>().WithMessage("*pehle se freight rate maujood*");
    }

    [Fact]
    public void UpdateFreightRate_Updates_And_Bumps_Version()
    {
        var writer = new CalculatorEntryWriter(_db, new FakeErrorLogPso());
        writer.AddFreightRate(new DateOnly(2026, 11, 2), 3200, 575, "first");

        writer.UpdateFreightRate(GetId("2026-11-02"), new DateOnly(2026, 11, 2), 3250, 580, "corrected");

        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT new_market, new_retail, total_freight, version, remarks FROM freight_rates WHERE effective_date = '2026-11-02'";
        using var r = cmd.ExecuteReader();
        r.Read();
        r.GetDouble(0).Should().Be(3250);
        r.GetDouble(2).Should().Be(3830);
        r.GetInt64(3).Should().Be(2, "edit par version +1 (audit trail)");
        r.GetString(4).Should().Be("corrected");
    }

    private long GetId(string date)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM freight_rates WHERE effective_date = @d";
        cmd.Parameters.AddWithValue("@d", date);
        return (long)cmd.ExecuteScalar()!;
    }

    private class FakeErrorLogPso : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "fake_error_log_pso.txt");
        public List<string> Entries { get; } = new();
        public void Critical(string operation, Exception exception) => Entries.Add($"CRITICAL {operation}: {exception.Message}");
        public void Error(string operation, Exception exception) => Entries.Add($"ERROR {operation}: {exception.Message}");
        public void Info(string operation, string message) => Entries.Add($"INFO {operation}: {message}");
    }
}
