using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.ViewModels;

/// <summary>Date-wise grid ki ek row — formatting pehle se done, color flags ke sath.</summary>
public class DailyImpactRowVm
{
    public string Date { get; init; } = "—";
    public string Diesel { get; init; } = "—";
    public string Current { get; init; } = "—";
    public string Recommended { get; init; } = "—";
    public string NetImpact { get; init; } = "—";
    public string RateStatus { get; init; } = "Official";

    /// <summary>True = recommended current se UPAR (shortfall) → RED. False = excess → GREEN.</summary>
    public bool IsShortfall { get; init; }
}

/// <summary>
/// Daily Impact page — user ke approved 4-part report template (21/24/28-Oct-2026) ka
/// exact WPF form: header, COMBINED DETAIL, MARKET/RETAIL panels (live formula text),
/// date-wise 2-decimal grid red/green, 21-day window.
/// Sirf ek engine (IFreightCalculator) — UI kabhi khud calculate nahi karti.
/// Sign conventions (approved docs): panel impact = Calculated − Confirmed;
/// net impact = Recommended − Current (positive = recommended upar = shortfall RED).
/// </summary>
public partial class DailyImpactViewModel : ViewModelBase
{
    private readonly IDailyImpactReader _reader;
    private readonly IErrorLogService _errorLog;

    public DailyImpactViewModel(IDailyImpactReader reader, IErrorLogService errorLog)
    {
        _reader = reader;
        _errorLog = errorLog;
    }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyMessage = "Working...";

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _reportDate = "—";

    // ----- COMBINED DETAIL (approved template section 3) -----
    [ObservableProperty] private string _confirmedMarket = "—";
    [ObservableProperty] private string _confirmedRetail = "—";
    [ObservableProperty] private string _confirmedCombined = "—";
    [ObservableProperty] private string _calculatedMarket = "—";
    [ObservableProperty] private string _calculatedRetail = "—";
    [ObservableProperty] private string _recommendedCombined = "—";
    [ObservableProperty] private string _netImpact = "—";

    /// <summary>True = recommended current se upar (shortfall) → net impact RED.</summary>
    [ObservableProperty] private bool _netImpactShortfall;

    // ----- MARKET / RETAIL panels (live formula text, approved template) -----
    [ObservableProperty] private string _marketFormula = "—";
    [ObservableProperty] private string _marketImpact = "—";
    [ObservableProperty] private string _retailFormula = "—";
    [ObservableProperty] private string _retailImpact = "—";

    [ObservableProperty] private string _dieselLine = "—";

    public ObservableCollection<DailyImpactRowVm> Rows { get; } = new();

    private static string Pkr(double value) =>
        "PKR " + value.ToString("N2", CultureInfo.InvariantCulture) + "/T";

    private static string SignedPkr(double value) =>
        (value >= 0 ? "+PKR " : "-PKR ") + Math.Abs(value).ToString("N2", CultureInfo.InvariantCulture) + "/T";

    private static string Signed(double value) =>
        (value >= 0 ? "+" : "-") + Math.Abs(value).ToString("N2", CultureInfo.InvariantCulture);

    private static string DdMmm(DateOnly d) =>
        d.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Calculating daily impact from HSD history...";
        try
        {
            // DB read + engine calculations UI thread se door — freeze-protection pattern.
            var report = await Task.Run(() => _reader.ReadWithCarryForwardToToday(21, null));
            Populate(report);
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Daily Impact load", ex);
            StatusMessage = "Daily Impact load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Populate(DailyImpactReport report)
    {
        Rows.Clear();

        if (report.ReportDate is null || report.LatestDiesel is null || report.Rows.Count == 0)
        {
            ReportDate = "—";
            DieselLine = "—";
            ConfirmedMarket = ConfirmedRetail = ConfirmedCombined = "—";
            CalculatedMarket = CalculatedRetail = RecommendedCombined = "—";
            NetImpact = "—";
            NetImpactShortfall = false;
            MarketFormula = MarketImpact = RetailFormula = RetailImpact = "—";
            StatusMessage = "No HSD data in the database — import the approved workbook from the Dashboard";
            return;
        }

        var s = CalculationSettings.ApprovedDefaults;
        var latest = report.Rows[^1];

        ReportDate = DdMmm(latest.Date);
        DieselLine = $"{ReportDate} — Diesel Rs {latest.DieselRate.ToString("N2", CultureInfo.InvariantCulture)}/L" +
                     (latest.IsCarryForward ? " (carry-forward)" : string.Empty);

        // COMBINED DETAIL — confirmed baselines change-controlled hain, calculated live hai.
        ConfirmedMarket = Pkr(s.MarketRate);
        ConfirmedRetail = Pkr(s.RetailRate);
        ConfirmedCombined = Pkr(s.CurrentTotal);
        CalculatedMarket = Pkr(latest.Calc.CalculatedMarketExact);
        CalculatedRetail = Pkr(latest.Calc.CalculatedRetailExact);
        RecommendedCombined = Pkr(latest.Calc.RecommendedExact);
        NetImpact = SignedPkr(latest.Calc.NetImpactExact);
        NetImpactShortfall = latest.Calc.NetImpactExact > 0;

        // Panels — live formula text (approved template jaisa: "3,128 × [1 + 50% × (389.80 ÷ 403.32 − 1)]").
        MarketFormula = $"{s.MarketRate.ToString("N0", CultureInfo.InvariantCulture)} × [1 + 50% × " +
                        $"({latest.DieselRate.ToString("N2", CultureInfo.InvariantCulture)} ÷ " +
                        $"{s.MarketDieselBase.ToString("N2", CultureInfo.InvariantCulture)} − 1)]";
        var marketImpactValue = latest.Calc.CalculatedMarketExact - s.MarketRate;
        MarketImpact = SignedPkr(marketImpactValue);

        RetailFormula = $"{s.RetailBase.ToString("N0", CultureInfo.InvariantCulture)} × [1 + 50% × " +
                        $"({latest.DieselRate.ToString("N2", CultureInfo.InvariantCulture)} ÷ " +
                        $"{s.RetailDieselBase.ToString("N2", CultureInfo.InvariantCulture)} − 1)]";
        var retailImpactValue = latest.Calc.CalculatedRetailExact - s.RetailRate;
        RetailImpact = SignedPkr(retailImpactValue);

        foreach (var r in report.Rows)
        {
            Rows.Add(new DailyImpactRowVm
            {
                Date = DdMmm(r.Date),
                Diesel = r.DieselRate.ToString("N2", CultureInfo.InvariantCulture),
                Current = Pkr(s.CurrentTotal),
                Recommended = Pkr(r.Calc.RecommendedExact),
                NetImpact = Signed(r.Calc.NetImpactExact),
                RateStatus = r.IsCarryForward ? "Carry-forward" : "Official",
                IsShortfall = r.Calc.NetImpactExact > 0,
            });
        }

        StatusMessage = $"Date-wise impact for {Rows.Count} days " +
                        $"(window {report.WindowDays} — approved Automation Settings B19) — calculated live by the engine";
    }
}
