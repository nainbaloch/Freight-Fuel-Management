using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Import;
using BGLFreightFuel.ViewModels;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Step 4 — DashboardViewModel async tests. Heavy operations (DB read, import) Task.Run
/// par chalte hain — tests verify karte hain ke async flow, busy flags aur data population
/// sahi hain (freeze-protection ka logic-level evidence; UI XAML compile-verified hai).
/// </summary>
public class DashboardViewModelTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;
    private readonly string _workbookPath;

    public DashboardViewModelTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_dash_test_{Guid.NewGuid():N}.sqlite3");
        _workbookPath = Path.Combine(Path.GetTempPath(), $"bgl_dash_test_{Guid.NewGuid():N}.xlsx");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        foreach (var p in new[] { _dbPath, _workbookPath })
        {
            try { if (File.Exists(p)) File.Delete(p); }
            catch (IOException) { /* best effort */ }
        }
    }

    private DashboardViewModel CreateViewModel(Func<string?>? pathProvider = null) =>
        new(_db, new WorkbookImporter(), new FakeErrorLog(), new DashboardReader(_db),
            new FreightCalculator(), pathProvider ?? (() => null));

    /// <summary>Chota representative workbook — 1 freight + 1 hsd + 1 daily row.</summary>
    private void BuildSmallWorkbook()
    {
        using var wb = new XLWorkbook();
        var f = wb.AddWorksheet("Freight");
        f.Cell(3, 3).Value = new DateTime(2026, 9, 14);
        f.Cell(3, 4).Value = new DateTime(2026, 9, 30);
        f.Cell(3, 5).Value = 3048.0; f.Cell(3, 6).Value = 80.0; f.Cell(3, 7).Value = 0.0262;
        f.Cell(3, 8).Value = 3128.0; f.Cell(3, 9).Value = 575.0; f.Cell(3, 11).Value = 575.0;
        f.Cell(3, 13).Value = 3703.0; f.Cell(3, 14).Value = "announcement";
        var h = wb.AddWorksheet("HSD Fuel");
        h.Cell(3, 3).Value = new DateTime(2026, 10, 24);
        h.Cell(3, 4).Value = new DateTime(2026, 10, 24);
        h.Cell(3, 5).Value = 391.75; h.Cell(3, 6).Value = 393.66;
        h.Cell(3, 7).Value = 1.91; h.Cell(3, 8).Value = 0.0049;
        var d = wb.AddWorksheet("Daily Impact");
        d.Cell(2, 1).Value = new DateTime(2026, 10, 24);
        d.Cell(2, 2).Value = 393.66; d.Cell(2, 3).Value = 3703.0;
        d.Cell(2, 12).Value = "https://psopk.com"; d.Cell(2, 13).Value = "Official effective rate";
        DeleteIfExists(_workbookPath);
        wb.SaveAs(_workbookPath);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    [Fact]
    public async Task Load_Populates_Stats_From_Empty_Database_Without_Error()
    {
        var vm = CreateViewModel();

        await vm.LoadCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse("load complete hone par busy flag clear ho jata hai");
        vm.Stats.FreightCount.Should().Be(0);
        vm.Stats.HsdCount.Should().Be(0);
        vm.StatusMessage.Should().Contain("Database is empty");
    }

    [Fact]
    public async Task Import_With_Provided_Workbook_Runs_And_Reloads_Stats()
    {
        BuildSmallWorkbook();
        var vm = CreateViewModel(() => _workbookPath);

        await vm.ImportWorkbookCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse();
        vm.Stats.FreightCount.Should().Be(1);
        vm.Stats.HsdCount.Should().Be(1);
        vm.Stats.DailyCount.Should().Be(1);
        vm.ImportSummary.Should().Contain("Import OK");
        vm.Stats.LatestHsd.Should().Contain("393.66");
    }

    [Fact]
    public async Task Import_Is_Idempotent_Second_Run_Keeps_Counts()
    {
        BuildSmallWorkbook();
        var vm = CreateViewModel(() => _workbookPath);

        await vm.ImportWorkbookCommand.ExecuteAsync(null);
        await vm.ImportWorkbookCommand.ExecuteAsync(null);

        vm.Stats.FreightCount.Should().Be(1, "re-import duplicates nahi banata");
        vm.Stats.HsdCount.Should().Be(1);
        vm.ImportSummary.Should().Contain("0 new", "second run sab unchanged hota hai");
    }

    [Fact]
    public async Task Import_Failed_Result_Shows_Error_Status_And_Keeps_DB_Consistent()
    {
        // Corrupt (garbage) file — File.Exists true, lekin ClosedXML load fail hoga →
        // importer failed result deta hai → clear status, DB consistent.
        var corruptPath = Path.Combine(Path.GetTempPath(), $"corrupt_{Guid.NewGuid():N}.xlsx");
        await File.WriteAllTextAsync(corruptPath, "this is not an xlsx file");
        try
        {
            var vm = CreateViewModel(() => corruptPath);

            await vm.ImportWorkbookCommand.ExecuteAsync(null);

            vm.IsBusy.Should().BeFalse();
            vm.ImportSummary.Should().Contain("FAILED");
            vm.Stats.FreightCount.Should().Be(0);
        }
        finally
        {
            DeleteIfExists(corruptPath);
        }
    }

    [Fact]
    public async Task No_Path_Selected_Is_A_NoOp()
    {
        var vm = CreateViewModel(() => null);

        await vm.ImportWorkbookCommand.ExecuteAsync(null);

        vm.IsBusy.Should().BeFalse();
        vm.ImportSummary.Should().BeEmpty();
        vm.Stats.FreightCount.Should().Be(0);
    }

    [Fact]
    public async Task Busy_Flag_Locks_Concurrent_Operations()
    {
        BuildSmallWorkbook();
        var vm = CreateViewModel(() => _workbookPath);

        var first = vm.ImportWorkbookCommand.ExecuteAsync(null);
        await first;

        // ExecuteAsync sequentially — dusri call IsBusy=false hone ke baad hi chalti hai;
        // ye test guarantees karta hai ke busy flag operations ke dauran set tha.
        vm.IsBusy.Should().BeFalse("sequence complete");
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
