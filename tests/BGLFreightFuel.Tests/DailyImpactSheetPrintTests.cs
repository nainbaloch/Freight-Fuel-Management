using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Printing;
using BGLFreightFuel.ViewModels;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Daily Impact menu — Excel sheet replica (13 columns, workbook values) aur approved
/// Daywise PDF print template (A3 landscape, English + Urdu) ke tests.
/// </summary>
public class DailyImpactSheetPrintTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public DailyImpactSheetPrintTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_sheet_test_{Guid.NewGuid():N}.sqlite3");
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

    private void SeedFreight(string date, double total, double newMarket, double newRetail)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO freight_rates (effective_date, total_freight, new_market, new_retail, remarks, hsd_basis_status, created_at, updated_at) VALUES (@d, @t, @m, @r, 'announcement', 'BASIS PENDING', @now, @now)";
        cmd.Parameters.AddWithValue("@d", date);
        cmd.Parameters.AddWithValue("@t", total);
        cmd.Parameters.AddWithValue("@m", newMarket);
        cmd.Parameters.AddWithValue("@r", newRetail);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task Revision_Report_Matches_Workbook_Table_Values()
    {
        // Workbook Freight Recommendation sheet ke values (engine se live):
        // 01-Nov-24: HSD 255.14 → formula retail 500.00, recommended 3245, gap 0 → aligned
        // 16-May-25: HSD 254.64 → formula retail 499.51, recommended 3349.51, gap −0.49 → aligned
        SeedHsd("2024-11-01", "2024-11-15", 251.29, 255.14);
        SeedHsd("2025-05-16", "2025-05-31", 256.64, 254.64);
        SeedFreight("2024-11-01", 3245, 2745, 500);
        SeedFreight("2025-05-16", 3350, 2850, 500);
        var vm = new RevisionReviewViewModel(
            new FreightAuditReader(_db),
            new FreightCalculator(),
            new DailyImpactReader(_db, new FreightCalculator()),
            new FakeErrorLogSheet());

        await vm.LoadCommand.ExecuteAsync(null);

        vm.Rows.Should().HaveCount(2);
        var first = vm.Rows[0]; // DESC — 2025-05-16 pehle
        first.FreightDate.Should().Be("16-May-25");
        first.LocalFreight.Should().Be("2,850.00");
        first.RetailFreight.Should().Be("500.00");
        first.ActualTotal.Should().Be("3,350.00");
        first.FormulaRetail.Should().Be("499.51", "cumulative retail @ effective HSD 254.64");
        first.RecommendedFreight.Should().Be("3,349.51", "local + formula retail");
        first.Gap.Should().Be("-0.49", "gap = recommended − actual (negative, workbook G column jaisa)");
        first.Recommendation.Should().Contain("aligned");
        var last = vm.Rows[1];
        last.FreightDate.Should().Be("01-Nov-24");
        last.FormulaRetail.Should().Be("500.00", "HSD 255.14 = base → retail 500");
        last.Gap.Should().Be("0.00");
        vm.CardLatestFreight.Should().Be("Rs 3,350.00");
        vm.CardCurrentHsd.Should().Contain("254.64");
    }

    [Fact]
    public async Task Revision_Report_Empty_Database_Shows_Import_Hint()
    {
        var vm = new RevisionReviewViewModel(
            new FreightAuditReader(_db),
            new FreightCalculator(),
            new DailyImpactReader(_db, new FreightCalculator()),
            new FakeErrorLogSheet());

        await vm.LoadCommand.ExecuteAsync(null);

        vm.Rows.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("No freight data in the database");
    }

    [Fact]
    public void Print_Builds_A3_English_Document_With_Template_Labels()
    {
        SeedHsd("2026-10-01", "2026-10-01", 399.64, 399.64);
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        var reader = new DailyImpactReader(_db, new FreightCalculator());
        var report = reader.Read(DateTime.DaysInMonth(2026, 10));
        var service = new DailyImpactPrintService(new FreightAuditReader(_db));

        var doc = service.Build(report, PrintLanguage.English);

        doc.Should().NotBeNull();
        doc.PageWidth.Should().Be(1587, "A3 landscape @96dpi (420mm)");
        doc.PageHeight.Should().Be(1122, "297mm");
        var text = FlattenText(doc);
        text.Should().Contain("FREIGHT RATE PERIOD SUMMARY");
        text.Should().Contain("DAYS PRINTED");
        text.Should().Contain("LATEST DIESEL (Rs/L)");
        text.Should().Contain("ACTUAL FREIGHT (Rs)");
        text.Should().Contain("RECOMMENDED FREIGHT (Rs)");
        text.Should().Contain("TOTAL DIFFERENCE (Rs)");
        text.Should().Contain("MONTHLY TOTAL");
        text.Should().Contain("October 2026");
        text.Should().Contain("DAYS 1–15");
        text.Should().Contain("DAYS 16–21", "end_day = 21 → dusra table 16–21");
        text.Should().Contain("BRIDGELINE GLOBAL LOGISTICS PVT LTD");
    }

    [Fact]
    public void Print_Builds_Urdu_Document_With_Template_Labels()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        var reader = new DailyImpactReader(_db, new FreightCalculator());
        var report = reader.Read(DateTime.DaysInMonth(2026, 10));
        var service = new DailyImpactPrintService(new FreightAuditReader(_db));

        var doc = service.Build(report, PrintLanguage.Urdu);

        var text = FlattenText(doc);
        text.Should().Contain("فریٹ ریٹ کی تفصیل");
        text.Should().Contain("ماہانہ کل");
        text.Should().Contain("مہینہ / سال");
        text.Should().Contain("اکتوبر 2026");
        doc.FlowDirection.Should().Be(FlowDirection.RightToLeft, "Urdu variant RTL hai (template direction rule)");
    }

    private static string FlattenText(FlowDocument doc)
    {
        var sb = new System.Text.StringBuilder();
        Collect(doc, sb);
        return sb.ToString();

        static void Collect(object? node, System.Text.StringBuilder builder)
        {
            if (node is System.Windows.Documents.Run run)
            {
                builder.Append(run.Text).Append(' ');
            }

            if (node is System.Windows.DependencyObject dep)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(dep))
                {
                    Collect(child, builder);
                }
            }
        }
    }

    private class FakeErrorLogSheet : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "fake_error_log_sheet.txt");
        public List<string> Entries { get; } = new();
        public void Critical(string operation, Exception exception) => Entries.Add($"CRITICAL {operation}: {exception.Message}");
        public void Error(string operation, Exception exception) => Entries.Add($"ERROR {operation}: {exception.Message}");
        public void Info(string operation, string message) => Entries.Add($"INFO {operation}: {message}");
    }
}
