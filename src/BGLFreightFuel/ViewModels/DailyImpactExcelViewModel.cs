using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.ViewModels;

/// <summary>Master workbook "Daily Impact" sheet ki ek row — 13 columns.</summary>
public class DailyExcelRowVm
{
    public string Date { get; init; } = "";
    public string Diesel { get; init; } = "";
    public string CurrentRate { get; init; } = "";
    public string MarketChangePct { get; init; } = "";
    public string MarketImpactPct { get; init; } = "";
    public string CalculatedMarket { get; init; } = "";
    public string CumulativeChangePct { get; init; } = "";
    public string RetailImpactPct { get; init; } = "";
    public string CalculatedRetail { get; init; } = "";
    public string Recommended { get; init; } = "";
    public string Impact { get; init; } = "";
    public bool ImpactNegative { get; init; }
    public bool ImpactPositive { get; init; }
    public string Source { get; init; } = "";
    public string Status { get; init; } = "";
}

/// <summary>
/// Daily Impact sheet (master workbook ka 13-column format) — approved engine se live,
/// 21-day window, carry-forward status. Freight Recommendation menu ka Tab 2.
/// </summary>
public partial class DailyImpactExcelViewModel : ViewModelBase
{
    private const string PsoSourceUrl = "https://psopk.com/fuel-prices/pol/archives";

    private readonly IDailyImpactReader _reader;
    private readonly IErrorLogService _errorLog;

    public DailyImpactExcelViewModel(IDailyImpactReader reader, IErrorLogService errorLog)
    {
        _reader = reader;
        _errorLog = errorLog;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private string _reportDate = "—";

    public ObservableCollection<DailyExcelRowVm> Rows { get; } = new();

    private static string Pct(double fraction) =>
        (fraction >= 0 ? "+" : "") + (fraction * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%";

    private static string N0(double value) =>
        value.ToString("N0", CultureInfo.InvariantCulture);

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Calculating daily impact (approved window 21 days)...";
        try
        {
            var report = await Task.Run(() => _reader.Read(21));
            Populate(report);
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Daily Impact sheet load", ex);
            StatusMessage = "Load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Populate(DailyImpactReport report)
    {
        Rows.Clear();
        if (report.ReportDate is null || report.Rows.Count == 0)
        {
            ReportDate = "—";
            StatusMessage = "No HSD data in the database — import the approved workbook from the Dashboard";
            return;
        }

        var s = CalculationSettings.ApprovedDefaults;
        ReportDate = report.ReportDate.Value.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

        foreach (var r in report.Rows)
        {
            Rows.Add(new DailyExcelRowVm
            {
                Date = r.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
                Diesel = r.DieselRate.ToString("N2", CultureInfo.InvariantCulture),
                CurrentRate = N0(s.CurrentTotal),
                MarketChangePct = Pct(r.Calc.MarketChangePct),
                MarketImpactPct = Pct(r.Calc.MarketImpactPct),
                CalculatedMarket = N0(r.Calc.CalculatedMarket),
                CumulativeChangePct = Pct(r.Calc.CumulativeChangePct),
                RetailImpactPct = Pct(r.Calc.RetailImpactPct),
                CalculatedRetail = N0(r.Calc.CalculatedRetail),
                Recommended = N0(r.Calc.Recommended),
                Impact = N0(r.Calc.Impact),
                ImpactNegative = r.Calc.Impact < 0,
                ImpactPositive = r.Calc.Impact > 0,
                Source = PsoSourceUrl,
                Status = r.IsCarryForward
                    ? "Carry-forward from last PSO effective rate"
                    : "Official effective rate",
            });
        }

        StatusMessage = $"{Rows.Count} din (approved 21-day window) — engine se live calculated, Excel Daily Impact sheet format";
    }
}
