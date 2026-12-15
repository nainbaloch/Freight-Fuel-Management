using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Documents;
using BGLFreightFuel.Models;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.FreightImpact;
using BGLFreightFuel.Services.Printing;
using BGLFreightFuel.ViewModels;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Freight Impact menu: Excel import (data checks), engine-based expected freight, PDF jaisa print document
/// aur ViewModel flow. Temp DB / temp Excel par — real app data aur real Excel files touch nahi hoti.
/// Expected numbers independent Python calculation se nikale gaye hain (BGL 50% formula, full precision,
/// har din ka Market aur Retail alag whole-rupee round half-up).
/// </summary>
public class FreightImpactTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;
    private readonly List<string> _tempFiles = new();

    public FreightImpactTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_fi_test_{Guid.NewGuid():N}.sqlite3");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles.Append(_dbPath))
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (IOException) { /* best effort */ }
        }
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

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

    private string WriteWorkbook(string[] headers, params object[][] rows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"bgl_fi_{Guid.NewGuid():N}.xlsx");
        _tempFiles.Add(path);

        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("bLine");
        for (var c = 0; c < headers.Length; c++)
        {
            sheet.Cell(1, c + 1).Value = headers[c];
        }

        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                switch (rows[r][c])
                {
                    case string s: cell.Value = s; break;
                    case DateTime dt: cell.Value = dt; break;
                    default: cell.Value = Convert.ToDouble(rows[r][c], CultureInfo.InvariantCulture); break;
                }
            }
        }

        workbook.SaveAs(path);
        return path;
    }

    private static readonly string[] StandardHeaders = { "Truck #", "Qty", "TLA DateTime", "Freight" };

    /// <summary>
    /// 1-Oct: A-1 = 6 x 10t (same row 6 baar), B-2 = 35t  -> 2 trips, 95t
    /// 2-Oct: A-1 = 60t, C-3 = 0t                          -> 2 trips (zero-qty trip bhi), 60t
    /// 5-Oct: D-4 = 35t (text date dd/MM/yy)               -> 1 trip, 35t (HSD rate database me nahi)
    /// E-5 ki Qty "abc" -> skip.
    /// </summary>
    private string SampleWorkbook()
    {
        var d1 = new DateTime(2026, 10, 1);
        var d2 = new DateTime(2026, 10, 2);
        return WriteWorkbook(StandardHeaders,
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "A-1", 10, d1, 3703 },
            new object[] { "B-2", 35, d1, 3703 },
            new object[] { "A-1", 60, d2, 3703 },
            new object[] { "C-3", 0, d2, 3703 },
            new object[] { "D-4", 35, "05/10/26", 3703 },
            new object[] { "E-5", "abc", d2, 3703 });
    }

    private FreightImpactService CreateService()
    {
        var calculator = new FreightCalculator();
        return new FreightImpactService(new DailyImpactReader(_db, calculator), calculator, _db);
    }

    private FreightImpactReport BuildSampleReport(out FreightImpactImport import)
    {
        SeedPeriod("2026-10-01", "2026-10-01", 399.64, 400.35);
        SeedPeriod("2026-10-02", "2026-10-02", 400.35, 399.34);
        var service = CreateService();
        import = service.ReadWorkbook(SampleWorkbook());
        return service.Build(import, 2026, 10);
    }

    private static string FlattenText(FlowDocument doc)
    {
        var sb = new System.Text.StringBuilder();
        Collect(doc, sb);
        return sb.ToString();

        static void Collect(object? node, System.Text.StringBuilder builder)
        {
            if (node is Run run)
            {
                builder.Append(run.Text).Append(' ');
            }

            if (node is DependencyObject dep)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(dep))
                {
                    Collect(child, builder);
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Excel import
    // ---------------------------------------------------------------------

    [Fact]
    public void ReadWorkbook_Reads_Rows_And_Flags_Data_Quality()
    {
        var import = CreateService().ReadWorkbook(SampleWorkbook());

        import.Success.Should().BeTrue();
        import.RowsRead.Should().Be(11);
        import.Rows.Should().HaveCount(10);
        import.RowsSkipped.Should().Be(1, "E-5 ki Qty 'abc' hai");
        import.ZeroQtyRows.Should().Be(1, "C-3 ki Qty 0 hai — include hoti hai, flag hoti hai");
        import.DuplicateLookingRows.Should().Be(5, "A-1 / 10 / 1-Oct 6 baar likhi hai -> 5 repeat");
        import.Warnings.Should().HaveCount(3);
        import.Rows.Should().Contain(r => r.Truck == "D-4" && r.Date == new DateOnly(2026, 10, 5),
            "text date 05/10/26 (dd/MM/yy) sahi parse honi chahiye");
    }

    [Fact]
    public void ReadWorkbook_Missing_Columns_Returns_Error()
    {
        var path = WriteWorkbook(new[] { "Foo", "Bar" }, new object[] { "x", 1 });

        var import = CreateService().ReadWorkbook(path);

        import.Success.Should().BeFalse();
        import.Error.Should().Contain("Could not find Truck #");
    }

    [Fact]
    public void ReadWorkbook_Accepts_Header_Name_Variants()
    {
        var path = WriteWorkbook(new[] { "Truck", "Tons", "Date", "Freight Rate" },
            new object[] { "A-1", 10, new DateTime(2026, 10, 3), 3703 });

        var import = CreateService().ReadWorkbook(path);

        import.Success.Should().BeTrue();
        import.Rows.Should().ContainSingle().Which.Date.Should().Be(new DateOnly(2026, 10, 3));
    }

    [Fact]
    public void ReadWorkbook_Never_Modifies_The_Source_File()
    {
        var path = SampleWorkbook();
        var before = SHA256.HashData(File.ReadAllBytes(path));

        CreateService().ReadWorkbook(path);

        SHA256.HashData(File.ReadAllBytes(path)).Should().Equal(before);
    }

    [Fact]
    public void GetMonths_Lists_Months_With_Row_Counts()
    {
        var service = CreateService();
        var import = service.ReadWorkbook(SampleWorkbook());

        var months = service.GetMonths(import);

        months.Should().ContainSingle();
        months[0].Year.Should().Be(2026);
        months[0].Month.Should().Be(10);
        months[0].RowCount.Should().Be(10);
    }

    // ---------------------------------------------------------------------
    // Calculation (approved engine + database HSD)
    // ---------------------------------------------------------------------

    [Fact]
    public void Build_Computes_Trips_Tons_Actual_And_Expected_From_Engine()
    {
        var report = BuildSampleReport(out _);

        report.Days.Should().HaveCount(3);

        var d1 = report.Days[0];
        d1.Date.Should().Be(new DateOnly(2026, 10, 1));
        d1.Trips.Should().Be(2);
        d1.Tons.Should().Be(95);
        d1.ActualAmount.Should().Be(351_785);
        d1.Hsd.Should().Be(400.35);
        d1.ExpectedRate!.Value.Should().BeApproximately(3758.77, 0.01);
        d1.MarketExpected.Should().Be(296_066);
        d1.RetailExpected.Should().Be(61_017);
        d1.ExpectedAmount.Should().Be(357_083);
        d1.Difference.Should().Be(-5_298, "Actual - Expected: negative = shortfall");

        var d2 = report.Days[1];
        d2.Trips.Should().Be(2, "zero-qty trip bhi trip count me aati hai");
        d2.Tons.Should().Be(60);
        d2.ActualAmount.Should().Be(222_180);
        d2.ExpectedAmount.Should().Be(225_232);
        d2.Difference.Should().Be(-3_052);
        d2.MarketDifference.Should().Be(926, "Market me excess (hara)");
        d2.RetailDifference.Should().Be(-3_978, "Retail me shortfall (laal)");
    }

    [Fact]
    public void Build_Does_Not_Invent_Expected_For_Days_Without_Hsd_Rate()
    {
        var report = BuildSampleReport(out _);

        var d5 = report.Days[2];
        d5.Date.Should().Be(new DateOnly(2026, 10, 5));
        d5.Hsd.Should().BeNull();
        d5.ExpectedAmount.Should().BeNull();
        d5.Difference.Should().BeNull();
        report.MissingHsdDates.Should().ContainSingle().Which.Should().Be(new DateOnly(2026, 10, 5));
    }

    [Fact]
    public void Build_Totals_Add_Up_And_Exclude_Unpriced_Days_From_Expected_And_Difference()
    {
        var report = BuildSampleReport(out _);

        report.Trips.Should().Be(5);
        report.Tons.Should().Be(190);
        report.ActualAmount.Should().Be(703_570);
        report.ExpectedAmount.Should().Be(582_315, "357,083 + 225,232 — 5-Oct (HSD missing) shamil nahi");
        report.Difference.Should().Be(-8_350, "-(5,298 + 3,052)");
        report.SplitAvailable.Should().BeTrue();
        (report.MarketExpected + report.RetailExpected).Should().Be(report.ExpectedAmount, "Market + Retail = Combined, rupee tak exact");
        report.MarketDifference.Should().Be(2_020, "-(-1,094 + -926)");
        report.RetailDifference.Should().Be(-10_370, "-(6,392 + 3,978)");
        (report.MarketDifference + report.RetailDifference).Should().Be(report.Difference);
    }

    [Fact]
    public void Build_Split_Is_Unavailable_When_Excel_Freight_Differs_From_Approved_Total()
    {
        var service = CreateService();
        var path = WriteWorkbook(StandardHeaders, new object[] { "A-1", 10, new DateTime(2026, 10, 1), 3600 });
        var import = service.ReadWorkbook(path);

        var report = service.Build(import, 2026, 10, _ => 400.35);

        report.SplitAvailable.Should().BeFalse("Freight 3,600 approved 3,703 se alag hai — Market/Retail split invent nahi hota");
        report.Days[0].MarketActual.Should().BeNull();
        report.Days[0].ActualAmount.Should().Be(36_000, "actual Excel ke apne Freight column se aata hai");
    }

    // ---------------------------------------------------------------------
    // Print document (preview aur print dono isi se)
    // ---------------------------------------------------------------------

    [Fact]
    public void Print_Combined_Document_Has_Template_Labels_And_A4_Size()
    {
        var report = BuildSampleReport(out _);

        var doc = new FreightImpactPrintService().Build(report, FreightImpactLayout.Combined, FreightImpactPageSize.A4Landscape);

        doc.PageWidth.Should().Be(1123, "A4 landscape @96dpi");
        doc.PageHeight.Should().Be(794);
        var text = FlattenText(doc);
        text.Should().Contain("BRIDGELINE GLOBAL LOGISTICS PVT LTD");
        text.Should().Contain("MONTH / YEAR: October 2026");
        text.Should().Contain("TOTAL TRIPS");
        text.Should().Contain("TOTAL TONNAGE (MT)");
        text.Should().Contain("ACTUAL FREIGHT (Rs)");
        text.Should().Contain("EXPECTED FREIGHT (Rs)");
        text.Should().Contain("TOTAL DIFFERENCE (Rs)");
        text.Should().Contain("FREIGHT RATE PERIOD SUMMARY");
        // Sirf data wale din: sample me 3 din hain, isliye heading DAYS 1–3 — khali 16–31 nahi
        text.Should().Contain("DAYS 1–5");
        text.Should().NotContain("DAYS 16");
        text.Should().Contain("MONTHLY TOTAL:  5 Trips | 190 MT | Actual Rs 703,570 | Expected Rs 582,315 | Difference Rs -8,350");
        text.Should().Contain("3,758.77", "1-Oct ka Expected / T");
        text.Should().Contain("HSD rate database me nahi", "5-Oct ka rate missing — note dikhna chahiye");
    }

    [Fact]
    public void Print_Hides_Trips_When_Toggle_Off()
    {
        var report = BuildSampleReport(out _);

        var doc = new FreightImpactPrintService().Build(report, FreightImpactLayout.Combined, FreightImpactPageSize.A4Landscape, showTrips: false);

        var text = FlattenText(doc);
        text.Should().NotContain("TOTAL TRIPS");
        text.Should().NotContain("TRIPS");
        text.Should().NotContain("5 Trips");
        text.Should().Contain("MONTHLY TOTAL:  190 MT");
        // Baki sab mehfooz rahe
        text.Should().Contain("TOTAL TONNAGE (MT)");
        text.Should().Contain("TOTAL DIFFERENCE (Rs)");
    }

    [Fact]
    public void Print_A3_Document_Uses_Template_A3_Size()
    {
        var report = BuildSampleReport(out _);

        var doc = new FreightImpactPrintService().Build(report, FreightImpactLayout.Combined, FreightImpactPageSize.A3Landscape);

        doc.PageWidth.Should().Be(1587, "A3 landscape @96dpi (420mm)");
        doc.PageHeight.Should().Be(1122);
    }

    [Fact]
    public void Print_Split_Document_Shows_Market_Retail_And_Combined_Groups()
    {
        var report = BuildSampleReport(out _);

        var doc = new FreightImpactPrintService().Build(report, FreightImpactLayout.MarketRetailSplit, FreightImpactPageSize.A4Landscape);

        var text = FlattenText(doc);
        text.Should().Contain("MARKET FREIGHT");
        text.Should().Contain("RETAIL FREIGHT");
        text.Should().Contain("COMBINED");
        text.Should().Contain("MARKET DIFFERENCE (Rs)");
        text.Should().Contain("RETAIL DIFFERENCE (Rs)");
        text.Should().Contain("NET DIFFERENCE (Rs)");
        text.Should().Contain("3,116.48", "1-Oct Market Expected / T");
        text.Should().Contain("642.28", "1-Oct Retail Expected / T");
    }

    [Fact]
    public void Print_Split_Falls_Back_To_Combined_When_Split_Unavailable()
    {
        var service = CreateService();
        var path = WriteWorkbook(StandardHeaders, new object[] { "A-1", 10, new DateTime(2026, 10, 1), 3600 });
        var report = service.Build(service.ReadWorkbook(path), 2026, 10, _ => 400.35);

        var doc = new FreightImpactPrintService().Build(report, FreightImpactLayout.MarketRetailSplit, FreightImpactPageSize.A4Landscape);

        var text = FlattenText(doc);
        text.Should().NotContain("MARKET FREIGHT");
        text.Should().Contain("TOTAL TRIPS");
    }

    // ---------------------------------------------------------------------
    // ViewModel flow
    // ---------------------------------------------------------------------

    [Fact]
    public async Task ViewModel_Import_Builds_Report_And_Print_Buttons_Call_Printer()
    {
        SeedPeriod("2026-10-01", "2026-10-01", 399.64, 400.35);
        SeedPeriod("2026-10-02", "2026-10-02", 400.35, 399.34);
        var path = SampleWorkbook();
        var jobs = new List<(string Title, bool Pdf, FreightImpactPageSize Size)>();
        var service = CreateService();
        var vm = new FreightImpactViewModel(
            service,
            new FreightImpactPrintService(),
            new FakeErrorLog(),
            pathProvider: () => path,
            printer: (_, title, pdf, size) => { jobs.Add((title, pdf, size)); return true; });

        vm.HasReport.Should().BeFalse();
        vm.IsEmpty.Should().BeTrue();

        await vm.ImportCommand.ExecuteAsync(null);

        vm.HasReport.Should().BeTrue();
        vm.Report!.Trips.Should().Be(5);
        vm.Report.Tons.Should().Be(190);
        vm.PreviewDocument.Should().NotBeNull();
        vm.Months.Should().ContainSingle();
        vm.SelectedMonth.Should().NotBeNull();
        vm.ImportNotes.Should().NotBeEmpty();
        vm.StatusMessage.Should().Contain("5 trips").And.Contain("190 MT");
        vm.FileName.Should().Be(Path.GetFileName(path));

        vm.PrintCommand.Execute(null);
        vm.SavePdfCommand.Execute(null);

        jobs.Should().HaveCount(2);
        jobs[0].Pdf.Should().BeFalse();
        jobs[1].Pdf.Should().BeTrue();
        jobs[0].Title.Should().Contain("October 2026");
        jobs[0].Size.Should().Be(FreightImpactPageSize.A4Landscape);

        vm.SelectedPageSize = FreightImpactViewModel.PageSizeChoices[1];
        vm.PreviewDocument!.PageWidth.Should().Be(1587, "A3 select karne par preview bhi A3 ho");
    }

    [Fact]
    public async Task ViewModel_Import_Of_Bad_File_Shows_Error_And_Keeps_Print_Disabled()
    {
        var path = WriteWorkbook(new[] { "Foo", "Bar" }, new object[] { "x", 1 });
        var vm = new FreightImpactViewModel(
            CreateService(), new FreightImpactPrintService(), new FakeErrorLog(),
            pathProvider: () => path,
            printer: (_, _, _, _) => true);

        await vm.ImportCommand.ExecuteAsync(null);

        vm.HasReport.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Import failed");
        vm.ImportNotes.Should().NotBeEmpty();
    }

    [Fact]
    public void ViewModel_Print_Without_Report_Does_Not_Call_Printer()
    {
        var called = false;
        var vm = new FreightImpactViewModel(
            CreateService(), new FreightImpactPrintService(), new FakeErrorLog(),
            pathProvider: () => null,
            printer: (_, _, _, _) => { called = true; return true; });

        vm.PrintCommand.Execute(null);

        called.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Import an Excel file first");
    }

    private sealed class FakeErrorLog : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "fake_error_log_fi.txt");
        public List<string> Entries { get; } = new();
        public void Critical(string operation, Exception exception) => Entries.Add($"CRITICAL {operation}: {exception.Message}");
        public void Error(string operation, Exception exception) => Entries.Add($"ERROR {operation}: {exception.Message}");
        public void Info(string operation, string message) => Entries.Add($"INFO {operation}: {message}");
    }

    [Fact]
    public void Build_Includes_Only_Selected_Month_Manual_Entries()
    {
        // Regression: merge me month filter nahi tha — doosre mahine ki entry bhi
        // report me aa jati thi aur same day-number par ToDictionary crash karta tha.
        var service = CreateService();
        service.SaveDayEntry(new DateOnly(2026, 7, 1), 150, 11);
        service.SaveDayEntry(new DateOnly(2026, 8, 1), 200, 12);
        service.SaveDayEntry(new DateOnly(2026, 11, 1), 240, 4);

        var emptyImport = new FreightImpactImport { FileName = "Manual entries" };

        var july = service.Build(emptyImport, 2026, 7);
        july.Days.Should().ContainSingle("sirf July ki entry");
        july.Days[0].Date.Should().Be(new DateOnly(2026, 7, 1));
        july.Tons.Should().Be(150);

        var aug = service.Build(emptyImport, 2026, 8);
        aug.Days.Should().ContainSingle();
        aug.Tons.Should().Be(200);

        var nov = service.Build(emptyImport, 2026, 11);
        nov.Days.Should().ContainSingle();
        nov.Tons.Should().Be(240);
    }
}
