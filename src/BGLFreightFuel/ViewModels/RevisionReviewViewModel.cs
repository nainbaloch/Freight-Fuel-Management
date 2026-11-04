using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.ViewModels;

/// <summary>Revisions table ki ek row — workbook Freight Recommendation sheet ka format.</summary>
public class RevisionRowVm
{
    public string FreightDate { get; init; } = "";
    public string LocalFreight { get; init; } = "";
    public string RetailFreight { get; init; } = "";
    public string ActualTotal { get; init; } = "";
    public string FormulaRetail { get; init; } = "";
    public string RecommendedFreight { get; init; } = "";
    public string Gap { get; init; } = "";
    public string Recommendation { get; init; } = "";
}

/// <summary>
/// "BGL Freight Revision Review Report" — master workbook ke Freight Recommendation sheet
/// ka exact display view (user-supplied PDF print jaisa):
/// navy title bar → 4 light-blue cards (dates ke sath) → Calculation|Value + Recommendation
/// panel → poori revisions table (Formula Retail/Recommended/Gap/Recommendation text) → PSO footer.
/// Per-revision Formula Retail = cumulative retail us freight date ke effective HSD par
/// (FreightAuditReader.EffectiveRateOn — approved engine). Top cards rounded engine values.
/// </summary>
public partial class RevisionReviewViewModel : ViewModelBase
{
    private readonly IFreightAuditReader _auditReader;
    private readonly IFreightCalculator _calculator;
    private readonly IErrorLogService _errorLog;

    public RevisionReviewViewModel(
        IFreightAuditReader auditReader,
        IFreightCalculator calculator,
        IErrorLogService errorLog)
    {
        _auditReader = auditReader;
        _calculator = calculator;
        _errorLog = errorLog;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Ready";

    // 4 header cards (value + date) — workbook light-blue tiles
    [ObservableProperty] private string _cardLatestFreight = "—";
    [ObservableProperty] private string _cardLatestFreightDate = "";
    [ObservableProperty] private string _cardCurrentHsd = "—";
    [ObservableProperty] private string _cardCurrentHsdDate = "";
    [ObservableProperty] private string _cardFormulaRetail = "—";
    [ObservableProperty] private string _cardFormulaRetailDate = "";
    [ObservableProperty] private string _cardRecommendedFreight = "—";
    [ObservableProperty] private string _cardRecommendedFreightDate = "";

    // Calculation | Value panel (8 rows — workbook jaisi)
    [ObservableProperty] private string _calcLatestLocalFreight = "—";
    [ObservableProperty] private string _calcActualRetailFreight = "—";
    [ObservableProperty] private string _calcActualTotalFreight = "—";
    [ObservableProperty] private string _calcHsdAtRevision = "—";
    [ObservableProperty] private string _calcCurrentHsd = "—";
    [ObservableProperty] private string _calcCurrentFormulaRetail = "—";
    [ObservableProperty] private string _calcRecommendedFreight = "—";
    [ObservableProperty] private string _calcGapVsRecommended = "—";

    public ObservableCollection<RevisionRowVm> Rows { get; } = new();

    private static string N2(double value) =>
        value.ToString("N2", CultureInfo.InvariantCulture);

    private static string Rs(double value) => "Rs " + N2(value);

    private static string DdMmmYy(DateOnly d) =>
        d.ToString("dd-MMM-yy", CultureInfo.InvariantCulture);

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Building Freight Revision Review Report...";
        try
        {
            var snapshot = await Task.Run(() => _auditReader.Read(50));
            Populate(snapshot);
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Revision Review Report load", ex);
            StatusMessage = "Load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Populate(FreightAuditSnapshot snapshot)
    {
        Rows.Clear();
        if (snapshot.Freight.Count == 0)
        {
            StatusMessage = "No freight data in the database — import the approved workbook from the Dashboard";
            return;
        }

        var s = CalculationSettings.ApprovedDefaults;
        var revisions = snapshot.Freight.OrderBy(f => f.Date).ToList();
        var latestFreight = revisions[^1];

        // Per-revision rows (workbook B/C/D/E/F/G/H columns):
        // Local = is revision ka new market; Retail = is revision ki new retail (chain);
        // Actual Total = total; Formula Retail = cumulative retail us date ke effective HSD par;
        // Recommended = Local + Formula Retail; Gap = Recommended − Actual Total.
        double? lastMarket = null;
        double? lastRetail = null;
        foreach (var f in revisions)
        {
            var local = f.NewMarket ?? lastMarket ?? s.MarketRate;
            var retail = f.NewRetail ?? lastRetail ?? s.RetailRate;
            lastMarket = local;
            lastRetail = retail;

            var diesel = _auditReader.EffectiveRateOn(f.Date);
            var formulaRetail = diesel is double d && d > 0
                ? s.RetailBase * (1 + 0.5 * (d - s.RetailDieselBase) / s.RetailDieselBase)
                : s.RetailBase; // HSD era se pehle — base retail (koi invention nahi)

            var recommended = local + formulaRetail;
            var gap = recommended - f.NewFreight;

            Rows.Add(new RevisionRowVm
            {
                FreightDate = DdMmmYy(f.Date),
                LocalFreight = N2(local),
                RetailFreight = N2(retail),
                ActualTotal = N2(f.NewFreight),
                FormulaRetail = N2(formulaRetail),
                RecommendedFreight = N2(recommended),
                Gap = (gap >= 0 ? "" : "-") + N2(Math.Abs(gap)),
                Recommendation = RecommendationText(gap),
            });
        }

        // Rows DESC (workbook/PDF: newest pehle)
        var desc = Rows.Reverse().ToList();
        Rows.Clear();
        foreach (var r in desc) Rows.Add(r);

        // Top cards — current (latest HSD) par rounded engine values
        var latestHsd = snapshot.Hsd.Count > 0 ? snapshot.Hsd[^1] : null;
        var currentRate = latestHsd?.NewHsd ?? 0;
        var rec = _calculator.CalculateRecommendation(currentRate > 0 ? currentRate : s.MarketDieselBase);

        CardLatestFreight = Rs(latestFreight.NewFreight);
        CardLatestFreightDate = DdMmmYy(latestFreight.Date);
        CardCurrentHsd = "Rs " + (latestHsd is null ? "—" : currentRate.ToString("N2", CultureInfo.InvariantCulture)) + "/L";
        CardCurrentHsdDate = latestHsd is null ? "" : DdMmmYy(latestHsd.End);
        CardFormulaRetail = Rs(rec.CalculatedRetail);
        CardFormulaRetailDate = latestHsd is null ? "" : DdMmmYy(latestHsd.End);
        CardRecommendedFreight = Rs(rec.Recommended);
        CardRecommendedFreightDate = latestHsd is null ? "" : DdMmmYy(latestHsd.End);

        // Calculation | Value panel (workbook jaisi 8 rows)
        CalcLatestLocalFreight = Rs(s.MarketRate);
        CalcActualRetailFreight = Rs(s.RetailRate);
        CalcActualTotalFreight = Rs(s.CurrentTotal);
        CalcHsdAtRevision = N2(s.MarketDieselBase);
        CalcCurrentHsd = latestHsd is null ? "—" : N2(currentRate);
        CalcCurrentFormulaRetail = Rs(rec.CalculatedRetail);
        CalcRecommendedFreight = Rs(rec.Recommended);
        CalcGapVsRecommended = (rec.Impact >= 0 ? "" : "-") + "Rs " + Math.Abs(rec.Impact).ToString("N2", CultureInfo.InvariantCulture);

        StatusMessage = $"Freight Revision Review Report — {Rows.Count} revisions, engine se live calculated";
    }

    /// <summary>Workbook recommendation text rules: ±0.50 ke andar aligned, warna upward/above.</summary>
    private static string RecommendationText(double gap)
    {
        if (Math.Abs(gap) <= 0.50)
        {
            return "Actual freight is aligned with the HSD-linked benchmark.";
        }

        return gap > 0
            ? $"An upward freight adjustment of Rs {gap:N2}/ton is indicated."
            : $"Actual freight is Rs {Math.Abs(gap):N2}/ton above the HSD-linked benchmark.";
    }
}
