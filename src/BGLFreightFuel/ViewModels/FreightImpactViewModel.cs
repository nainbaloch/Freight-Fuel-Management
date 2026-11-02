using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Printing;
using Microsoft.Win32;

namespace BGLFreightFuel.ViewModels;

public sealed class FreightImpactRowVm
{
    public string Date { get; init; } = "";
    public string Trips { get; init; } = "";
    public string Tonnage { get; init; } = "";
    public string Hsd { get; init; } = "";
    public string MarketActual { get; init; } = "";
    public string MarketExpectedRate { get; init; } = "";
    public string MarketExpected { get; init; } = "";
    public string MarketDifference { get; init; } = "";
    public string RetailActual { get; init; } = "";
    public string RetailExpectedRate { get; init; } = "";
    public string RetailExpected { get; init; } = "";
    public string RetailDifference { get; init; } = "";
    public string CombinedActual { get; init; } = "";
    public string CombinedExpectedRate { get; init; } = "";
    public string CombinedExpected { get; init; } = "";
    public string CombinedDifference { get; init; } = "";
}

public partial class FreightImpactViewModel : ViewModelBase
{
    private readonly IFreightImpactService _service;
    private readonly IErrorLogService _errorLog;
    private readonly Func<string?> _filePicker;

    public FreightImpactViewModel(IFreightImpactService service, IErrorLogService errorLog, Func<string?>? filePicker = null)
    {
        _service = service;
        _errorLog = errorLog;
        _filePicker = filePicker ?? PickWorkbook;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Ready";
    [ObservableProperty] private string _statusMessage = "Import the approved B-line Excel workbook to build the date-wise report.";
    [ObservableProperty] private string _sourceFile = "No workbook imported";
    [ObservableProperty] private string _period = "—";
    [ObservableProperty] private string _totalTrips = "—";
    [ObservableProperty] private string _totalTonnage = "—";
    [ObservableProperty] private string _actualFreight = "—";
    [ObservableProperty] private string _expectedFreight = "—";
    [ObservableProperty] private string _netDifference = "—";
    [ObservableProperty] private string _marketDifference = "—";
    [ObservableProperty] private string _retailDifference = "—";
    [ObservableProperty] private string _combinedRate = "—";
    [ObservableProperty] private string _missingHsd = "";
    public ObservableCollection<FreightImpactRowVm> Rows { get; } = new();
    public FreightImpactReport? CurrentReport { get; private set; }

    public static string? PickWorkbook()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select BGL B-Line master workbook",
            Filter = "Excel Workbook (*.xlsx;*.xlsm)|*.xlsx;*.xlsm",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (IsBusy) return;
        var path = _filePicker();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        IsBusy = true;
        BusyMessage = "Reading Excel workbook and calculating daily freight impact...";
        try
        {
            var report = await Task.Run(() => _service.Import(path));
            CurrentReport = report;
            Populate(report);
            StatusMessage = report.MissingDieselDays == 0
                ? $"Import complete — {report.Rows.Count} dates, {report.Trips:N0} truck/date trips and {report.Tonnage:N0} MT."
                : $"Import complete with {report.MissingDieselDays} date(s) missing saved HSD rates. Expected amounts are blank for those dates.";
            _errorLog.Info("Freight Impact import", $"{path}; {report.Trips} trips; {report.Tonnage} MT");
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight Impact import", ex);
            StatusMessage = $"Import failed: {ex.Message}";
        }
        finally { IsBusy = false; BusyMessage = "Ready"; }
    }

    private void Populate(FreightImpactReport report)
    {
        Rows.Clear();
        foreach (var r in report.Rows)
        {
            Rows.Add(new FreightImpactRowVm
            {
                Date = r.Date.ToString("dd-MMM-yyyy"),
                Trips = r.Trips.ToString("N0"),
                Tonnage = Money(r.Tonnage),
                Hsd = r.DieselRate is decimal d ? d.ToString("N2") : "—",
                MarketActual = Money(r.MarketActual),
                MarketExpectedRate = Rate(r.MarketExpectedRate),
                MarketExpected = r.DieselRate is null ? "—" : Money(r.MarketExpected),
                MarketDifference = r.DieselRate is null ? "—" : Signed(r.MarketDifference),
                RetailActual = Money(r.RetailActual),
                RetailExpectedRate = Rate(r.RetailExpectedRate),
                RetailExpected = r.DieselRate is null ? "—" : Money(r.RetailExpected),
                RetailDifference = r.DieselRate is null ? "—" : Signed(r.RetailDifference),
                CombinedActual = Money(r.CombinedActual),
                CombinedExpectedRate = r.DieselRate is null ? "—" : Rate(r.CombinedExpectedRate),
                CombinedExpected = r.DieselRate is null ? "—" : Money(r.CombinedExpected),
                CombinedDifference = r.DieselRate is null ? "—" : Signed(r.CombinedDifference),
            });
        }
        SourceFile = report.SourceFile;
        Period = $"{report.FromDate:dd-MMM-yyyy} to {report.ToDate:dd-MMM-yyyy}";
        TotalTrips = report.Trips.ToString("N0");
        TotalTonnage = Money(report.Tonnage);
        ActualFreight = Money(report.CombinedActual);
        ExpectedFreight = report.MissingDieselDays == 0 ? Money(report.CombinedExpected) : "PARTIAL";
        NetDifference = report.MissingDieselDays == 0 ? Signed(report.CombinedDifference) : "PARTIAL";
        MarketDifference = report.MissingDieselDays == 0 ? Signed(report.MarketDifference) : "PARTIAL";
        RetailDifference = report.MissingDieselDays == 0 ? Signed(report.RetailDifference) : "PARTIAL";
        CombinedRate = report.CombinedRate.ToString("N2");
        MissingHsd = report.MissingDieselDays > 0
            ? $"Warning: {report.MissingDieselDays} date(s) have no HSD rate in the local database. No rate was guessed."
            : "All report dates matched a saved HSD rate.";
    }

    public FreightImpactReport? GetReport() => CurrentReport;
    public FlowDocument BuildPrintDocument() => CurrentReport is null
        ? throw new InvalidOperationException("Import a workbook before printing.")
        : _service.BuildDocument(CurrentReport);

    private static string Money(decimal v) => v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    private static string Rate(decimal v) => v.ToString("N2", System.Globalization.CultureInfo.InvariantCulture);
    private static string Signed(decimal v) => (v > 0 ? "+" : v < 0 ? "-" : "") + Money(Math.Abs(v));
}
