using System.Globalization;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.ViewModels;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Daily Impact page — approved 4-part report template (21/24/28-Oct-2026 user documents)
/// ke exact golden values, DailyImpactReader ke per-day/carry-forward/window semantics,
/// aur ViewModel ka async load flow. Temp DBs par — real app data touch nahi hota.
/// </summary>
public class DailyImpactTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public DailyImpactTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_daily_test_{Guid.NewGuid():N}.sqlite3");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); }
        catch (IOException) { /* best effort */ }
    }

    private void SeedPeriod(string start, string end, double oldRate, double newRate)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, created_at, updated_at)
                            VALUES (@s, @e, @o, @n, @t, @t)";
        cmd.Parameters.AddWithValue("@s", start);
        cmd.Parameters.AddWithValue("@e", end);
        cmd.Parameters.AddWithValue("@o", oldRate);
        cmd.Parameters.AddWithValue("@n", newRate);
        cmd.Parameters.AddWithValue("@t", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private DailyImpactReader CreateReader() => new(_db, new FreightCalculator());

    // =====================================================================
    // Golden values — approved 4-part report documents (user-supplied template)
    // =====================================================================

    [Theory]
    [InlineData(389.80, 3075.57, 631.95, 3707.52, 4.52)]   // Part 1 (21-Oct-2026 report)
    [InlineData(393.66, 3090.54, 635.73, 3726.27, 23.27)]  // Part 2 (24-Oct-2026 report)
    [InlineData(398.07, 3107.64, 640.05, 3747.69, 44.69)]  // Part 3 (28-Oct-2026 report)
    [InlineData(399.82, 3114.43, 641.77, 3756.19, 53.19)]  // 29-Oct diesel — approved 403.32 baseline
    public void Exact_Values_Match_Approved_Report_Documents(
        double diesel, double market, double retail, double recommended, double netImpact)
    {
        var result = new FreightCalculator().CalculateRecommendation(diesel);

        result.CalculatedMarketExact.Should().BeApproximately(market, 0.01, $"market @ {diesel}");
        result.CalculatedRetailExact.Should().BeApproximately(retail, 0.01, $"retail @ {diesel}");
        result.RecommendedExact.Should().BeApproximately(recommended, 0.01, $"recommended @ {diesel}");
        result.NetImpactExact.Should().BeApproximately(netImpact, 0.01, $"net impact @ {diesel}");
    }

    [Fact]
    public void Rounded_Python_Parity_Still_Holds_Alongside_Exact_Values()
    {
        var result = new FreightCalculator().CalculateRecommendation(393.66);

        // Step 3 golden values (Python bgl_app.calculate() parity) — unchanged rehne chahiye.
        result.CalculatedMarket.Should().Be(3091);
        result.CalculatedRetail.Should().Be(636);
        result.Recommended.Should().Be(3727);
        // Exact values rounded int se ±1 ke andar hote hain (same formula, sirf rounding ka farq).
        Math.Abs(result.CalculatedMarket - result.CalculatedMarketExact).Should().BeLessOrEqualTo(1);
    }

    // =====================================================================
    // DailyImpactReader — per-day series, carry-forward, window
    // =====================================================================

    [Fact]
    public void Reader_Builds_Daily_Series_With_CarryForward_On_Gap_Days()
    {
        SeedPeriod("2026-10-20", "2026-10-20", 396.96, 389.27);
        SeedPeriod("2026-10-21", "2026-10-21", 389.27, 389.80);
        SeedPeriod("2026-10-22", "2026-10-22", 389.80, 390.11);
        SeedPeriod("2026-10-24", "2026-10-26", 390.11, 393.66); // 23-Oct gap → carry-forward

        var report = CreateReader().Read(21);

        report.ReportDate.Should().Be(new DateOnly(2026, 10, 26));
        report.Rows.Should().HaveCount(7);

        var gapDay = report.Rows.Single(r => r.Date == new DateOnly(2026, 10, 23));
        gapDay.DieselRate.Should().Be(390.11, "gap din par pichhla official rate carry-forward hota hai");
        gapDay.IsCarryForward.Should().BeTrue();

        var officialDay = report.Rows.Single(r => r.Date == new DateOnly(2026, 10, 25));
        officialDay.DieselRate.Should().Be(393.66);
        officialDay.IsCarryForward.Should().BeFalse();

        var last = report.Rows[^1];
        last.DieselRate.Should().Be(393.66);
        last.Calc.RecommendedExact.Should().BeApproximately(3726.27, 0.01);
        last.Calc.NetImpactExact.Should().BeApproximately(23.27, 0.01);
    }

    [Fact]
    public void Reader_Window_Takes_Last_21_Days()
    {
        var start = new DateOnly(2026, 9, 1);
        for (var i = 0; i < 30; i++)
        {
            var day = start.AddDays(i);
            SeedPeriod(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                       day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 390, 393.66);
        }

        var report = CreateReader().Read(21);

        report.Rows.Should().HaveCount(21, "approved window 21 din hai (Automation Settings B19)");
        report.Rows[0].Date.Should().Be(new DateOnly(2026, 9, 10));
        report.Rows[^1].Date.Should().Be(new DateOnly(2026, 9, 30));
    }

    [Fact]
    public void Reader_Handles_Invalid_End_Date_Without_Crash()
    {
        // Documented anomaly (13-Aug End<Start) — reader invent nahi karta, single-day treat.
        SeedPeriod("2026-08-13", "2026-08-01", 382.25, 382.79);
        SeedPeriod("2026-08-14", "2026-08-15", 382.79, 383.95);

        var report = CreateReader().Read(21);

        report.ReportDate.Should().Be(new DateOnly(2026, 8, 15));
        report.Rows.Select(r => r.Date).Should().Equal(
            new DateOnly(2026, 8, 13), new DateOnly(2026, 8, 14), new DateOnly(2026, 8, 15));
    }

    [Fact]
    public void Reader_On_Empty_Database_Returns_Empty_Report()
    {
        var report = CreateReader().Read(21);

        report.ReportDate.Should().BeNull();
        report.Rows.Should().BeEmpty();
    }

    // =====================================================================
    // ViewModel — async load, population, failure path
    // =====================================================================

    [Fact]
    public async Task ViewModel_Load_Populates_Approved_Template_Values()
    {
        SeedPeriod("2026-10-20", "2026-10-20", 396.96, 389.27);
        SeedPeriod("2026-10-21", "2026-10-21", 389.27, 389.80);
        SeedPeriod("2026-10-22", "2026-10-22", 389.80, 390.11);
        SeedPeriod("2026-10-24", "2026-10-26", 390.11, 393.66);
        
        // Test-specific reader that fixes "today" to 26-Oct-2026
        var fixedToday = new DateOnly(2026, 10, 26);
        var testReader = new TestableReader(_db, new FreightCalculator(), fixedToday);
        
        var vm = new DailyImpactViewModel(testReader, new FakeErrorLog());

        await vm.LoadCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse();
        vm.ReportDate.Should().Be("26-Oct-2026");
        vm.ConfirmedMarket.Should().Be("PKR 3,128.00/T");
        vm.ConfirmedRetail.Should().Be("PKR 575.00/T");
        vm.ConfirmedCombined.Should().Be("PKR 3,703.00/T");
        vm.CalculatedMarket.Should().Be("PKR 3,090.54/T");
        vm.CalculatedRetail.Should().Be("PKR 635.73/T");
        vm.RecommendedCombined.Should().Be("PKR 3,726.27/T");
        vm.NetImpact.Should().Be("+PKR 23.27/T");
        vm.NetImpactShortfall.Should().BeTrue("recommended current se upar hai → shortfall RED");
        vm.MarketFormula.Should().Contain("3,128 × [1 + 50% × (393.66 ÷ 403.32 − 1)]");
        vm.RetailFormula.Should().Contain("500 × [1 + 50% × (393.66 ÷ 255.14 − 1)]");
        vm.Rows.Should().HaveCount(7);
        vm.Rows.First(r => r.Date == "23-Oct-2026").RateStatus.Should().Be("Carry-forward");
        vm.Rows.Single(r => r.Date == "26-Oct-2026").NetImpact.Should().Be("+23.27");
    }

    private class TestableReader : DailyImpactReader
    {
        private readonly DateOnly _fixedToday;
        public TestableReader(IDatabaseService db, IFreightCalculator calc, DateOnly fixedToday) : base(db, calc)
        {
            _fixedToday = fixedToday;
        }
        public override DailyImpactReport ReadWithCarryForwardToToday(int windowDays = 21, DateOnly? today = null)
        {
            return base.ReadWithCarryForwardToToday(windowDays, _fixedToday);
        }
    }

    [Fact]
    public async Task ViewModel_On_Empty_Database_Shows_Import_Hint()
    {
        var vm = new DailyImpactViewModel(CreateReader(), new FakeErrorLog());

        await vm.LoadCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse();
        vm.ReportDate.Should().Be("—");
        vm.Rows.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("No HSD data in the database");
    }

    [Fact]
    public async Task ViewModel_Reader_Failure_Is_Logged_Not_Crashed()
    {
        var errorLog = new FakeErrorLog();
        var throwingReader = new ThrowingReader();
        var vm = new DailyImpactViewModel(throwingReader, errorLog);

        await vm.LoadCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse();
        vm.StatusMessage.Should().Contain("failed");
        errorLog.Entries.Should().Contain(e => e.Contains("Daily Impact load"));
    }

    private class ThrowingReader : IDailyImpactReader
    {
        public DailyImpactReport Read(int windowDays = 21) =>
            throw new InvalidOperationException("boom — simulated reader failure");

        public DailyImpactReport ReadWithCarryForwardToToday(int windowDays = 21, DateOnly? today = null) =>
            throw new InvalidOperationException("boom — simulated reader failure");

        public DailyImpactPersistedRow? ReadLatestPersisted() => null;
    }

    private class FakeErrorLog : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "fake_error_log.txt");
        public List<string> Entries { get; } = new();
        public void Critical(string operation, Exception exception) => Entries.Add($"CRITICAL {operation}: {exception.Message}");
        public void Error(string operation, Exception exception) => Entries.Add($"ERROR {operation}: {exception.Message}");
        public void Info(string operation, string message) => Entries.Add($"INFO {operation}: {message}");
    }
}
