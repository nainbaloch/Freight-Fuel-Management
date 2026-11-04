using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Import;
using Microsoft.Win32;

namespace BGLFreightFuel.ViewModels;

/// <summary>
/// Dashboard — pehla functional menu (Step 4). Heavy kaam (DB read, workbook import)
/// Task.Run par UI thread se door chalta hai; LoadingOverlay input block karta hai —
/// main screen kabhi "Not Responding" nahi hoti.
/// Freight Recommendation panel workbook ke Freight Recommendation sheet jaisa hi hai:
/// LATEST FREIGHT | CURRENT HSD | FORMULA RETAIL | RECOMMENDED FREIGHT + Calculation block.
/// </summary>
public partial class DashboardViewModel : ViewModelBase
{
    private readonly IDatabaseService _database;
    private readonly IWorkbookImporter _importer;
    private readonly IErrorLogService _errorLog;
    private readonly IDashboardReader _reader;
    private readonly IFreightCalculator _calculator;
    private readonly Func<string?> _workbookPathProvider;

    public DashboardViewModel(
        IDatabaseService database,
        IWorkbookImporter importer,
        IErrorLogService errorLog,
        IDashboardReader reader,
        IFreightCalculator calculator,
        Func<string?>? workbookPathProvider = null)
    {
        _database = database;
        _importer = importer;
        _errorLog = errorLog;
        _reader = reader;
        _calculator = calculator;
        _workbookPathProvider = workbookPathProvider ?? DefaultWorkbookPathProvider;
    }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyMessage = "Working...";

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _importSummary = string.Empty;

    [ObservableProperty]
    private DashboardStats _stats = new();

    // ----- Freight Recommendation panel (workbook sheet jaisa) -----

    [ObservableProperty] private string _cardLatestFreight = "—";
    [ObservableProperty] private string _cardCurrentHsd = "—";
    [ObservableProperty] private string _cardFormulaRetail = "—";
    [ObservableProperty] private string _cardRecommended = "—";

    [ObservableProperty] private string _calcLatestLocalFreight = "—";
    [ObservableProperty] private string _calcActualRetail = "—";
    [ObservableProperty] private string _calcActualTotal = "—";
    [ObservableProperty] private string _calcHsdAtRevision = "—";
    [ObservableProperty] private string _calcCurrentHsd = "—";
    [ObservableProperty] private string _calcFormulaRetail = "—";
    [ObservableProperty] private string _calcRecommendedFreight = "—";
    [ObservableProperty] private string _calcGapVsRecommended = "—";
    [ObservableProperty] private bool _gapNegative;

    private void UpdateRecommendationPanel(DashboardStats stats)
    {
        var s = CalculationSettings.ApprovedDefaults;

        if (stats.LatestHsdRateValue is not double rate)
        {
            CardLatestFreight = CardCurrentHsd = CardFormulaRetail = CardRecommended = "—";
            CalcLatestLocalFreight = CalcActualRetail = CalcActualTotal = "—";
            CalcHsdAtRevision = CalcCurrentHsd = CalcFormulaRetail = "—";
            CalcRecommendedFreight = CalcGapVsRecommended = "—";
            GapNegative = false;
            return;
        }

        var rec = _calculator.CalculateRecommendation(rate);

        CardLatestFreight = $"Rs {s.CurrentTotal:N0}/T";
        CardCurrentHsd = $"Rs {rate:N2}/L";
        CardFormulaRetail = $"Rs {rec.CalculatedRetail:N0}/T";
        CardRecommended = $"Rs {rec.Recommended:N0}/T";

        CalcLatestLocalFreight = $"Rs {s.MarketRate:N0}/T";
        CalcActualRetail = $"Rs {s.RetailRate:N0}/T";
        CalcActualTotal = $"Rs {s.CurrentTotal:N0}/T";
        CalcHsdAtRevision = $"Rs {s.MarketDieselBase:N2}/L";
        CalcCurrentHsd = $"{stats.LatestHsdDateRaw} - Rs {rate:N2}/L";
        CalcFormulaRetail = $"Rs {rec.CalculatedRetail:N0}/T";
        CalcRecommendedFreight = $"Rs {rec.Recommended:N0}/T";
        var gap = stats.LatestFreightTotal - rec.Recommended;
        CalcGapVsRecommended = gap is double gapValue ? GapText(gapValue) : "—";
        GapNegative = gap is double g && g < 0;
    }

    private static string GapText(double v) =>
        v < 0 ? $"-Rs {Math.Abs(v):N0}/T" : $"Rs {v:N0}/T";

    public static string? DefaultWorkbookPathProvider()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select approved BGL workbook",
            Filter = "Excel Workbook|*.xlsx;*.xlsm",
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Loading dashboard data...";
        try
        {
            // DB read UI thread se door — freeze protection pattern.
            Stats = await Task.Run(_reader.Read);
            UpdateRecommendationPanel(Stats);
            StatusMessage = Stats.FreightCount > 0
                ? "Dashboard data loaded from local database"
                : "Database is empty — import the approved workbook from the Dashboard";
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Dashboard load", ex);
            StatusMessage = "Dashboard load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportWorkbookAsync()
    {
        if (IsBusy) return;

        var workbookPath = _workbookPathProvider();
        if (string.IsNullOrEmpty(workbookPath) || !File.Exists(workbookPath))
        {
            return;
        }

        IsBusy = true;
        BusyMessage = $"Importing {Path.GetFileName(workbookPath)}...";
        ImportSummary = string.Empty;
        try
        {
            IProgress<string> progress = new Progress<string>(message => BusyMessage = message);
            progress.Report("Reading workbook (read-only)...");
            var result = await Task.Run(() => _importer.Import(workbookPath, _database));

            if (result.Success)
            {
                var sheets = string.Join(", ", result.Reconciliation.Sheets.Select(s => $"{s.Sheet}: {s.Inserted} new, {s.Unchanged} unchanged"));
                ImportSummary = $"Import OK — {sheets}. Flagged: {result.Reconciliation.Sheets.Sum(s => s.Flagged)}.";
                StatusMessage = $"Import complete ({result.Reconciliation.Sheets.Sum(s => s.RowsExamined)} rows examined)";
                _errorLog.Info("Dashboard import", $"Workbook imported: {workbookPath}");
            }
            else
            {
                ImportSummary = $"Import FAILED — {result.Error}";
                StatusMessage = "Import failed — status recorded in import_runs";
                _errorLog.Error("Dashboard import", new InvalidOperationException(result.Error ?? "unknown"));
            }

            BusyMessage = "Refreshing dashboard...";
            Stats = await Task.Run(_reader.Read);
            UpdateRecommendationPanel(Stats);
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Dashboard import", ex);
            ImportSummary = $"Import error — {ex.Message}";
            StatusMessage = "Import error — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
