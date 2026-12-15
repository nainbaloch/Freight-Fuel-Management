using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Navigation;
using Microsoft.Win32;

namespace BGLFreightFuel.ViewModels;

/// <summary>Audit table ki rendered row — web render() ki row HTML ka barabar.</summary>
public class AuditRowVm
{
    public string Date { get; init; } = "—";
    public string BasisLabel { get; init; } = "—";
    public string OldHsd { get; init; } = "";
    public string CurrentHsd { get; init; } = "";
    public string HsdDiff { get; init; } = "";
    public bool HsdDiffNegative { get; init; }
    public string HsdPct { get; init; } = "";
    public bool HsdPctNegative { get; init; }
    public string OldFreight { get; init; } = "";
    public string ImpactPct { get; init; } = "";
    public string ExpectedIncDec { get; init; } = "";
    public string ExpectedNewFreight { get; init; } = "";
    public string ActualFreight { get; init; } = "";
    public string ActualIncDec { get; init; } = "";
    public string ActualPct { get; init; } = "";
    public string VariancePp { get; init; } = "";
    public bool VarianceNegative { get; init; }
    public string Status { get; init; } = "";
    public string Note { get; init; } = "";

    /// <summary>Basis Pending rows web me colspan text ke sath render hote hain.</summary>
    public bool IsPending { get; init; }

    public string PendingText { get; init; } = "";
    public DateOnly RowDate { get; init; }
}

public class TrailRowVm
{
    public string Date { get; init; } = "—";
    public string CurrentHsd { get; init; } = "";
    public string ChangePct { get; init; } = "";
    public bool ChangePctNegative { get; init; }
    public string Recommended { get; init; } = "";
}

/// <summary>
/// Date wise Impact — web tool menu 1 ka exact WPF port: KPI strip (4), recommendation
/// trail, filters (display-only), 17-column audit table with badges aur Edit/Delete,
/// CSV export. Sirf Calculator Save naya data banata hai (web rule §4).
/// </summary>
public partial class DateWiseImpactViewModel : ViewModelBase
{
    private readonly IFreightAuditReader _reader;
    private readonly IDailyImpactReader _dailyReader;
    private readonly ICalculatorEntryWriter _writer;
    private readonly IErrorLogService _errorLog;
    private readonly ICalculatorDraftHolder _draftHolder;
    private readonly INavigationService _navigation;

    private FreightAuditSnapshot _snapshot = new();

    public DateWiseImpactViewModel(
        IFreightAuditReader reader,
        IDailyImpactReader dailyReader,
        ICalculatorEntryWriter writer,
        IErrorLogService errorLog,
        ICalculatorDraftHolder draftHolder,
        INavigationService navigation)
    {
        _reader = reader;
        _dailyReader = dailyReader;
        _writer = writer;
        _errorLog = errorLog;
        _draftHolder = draftHolder;
        _navigation = navigation;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private string _saveStatus = "";

    // KPI strip
    [ObservableProperty] private string _kpiLatestFreight = "—";
    [ObservableProperty] private string _kpiLatestHsd = "—";
    [ObservableProperty] private string _kpiRecommended = "—";
    [ObservableProperty] private string _kpiAdjustment = "—";

    // Trail
    [ObservableProperty] private string _trailSubtitle = "";
    public ObservableCollection<TrailRowVm> TrailRows { get; } = new();

    // Filters (web controls — display-only)
    [ObservableProperty] private DateTime? _fromDate;
    [ObservableProperty] private DateTime? _toDate;
    [ObservableProperty] private string _selectedMonth = "All";
    [ObservableProperty] private string _selectedStatus = "All";
    [ObservableProperty] private string _selectedFuel = "All";
    [ObservableProperty] private string _impactText = "50";

    public ObservableCollection<string> MonthOptions { get; } = new()
    { "All", "01 Jan", "02 Feb", "03 Mar", "04 Apr", "05 May", "06 Jun", "07 Jul", "08 Aug", "09 Sep", "10 Oct", "11 Nov", "12 Dec" };
    public ObservableCollection<string> StatusOptions { get; } = new()
    { "All", "Aligned", "Over Adjusted", "Under Adjusted", "Direction Mismatch", "Basis Pending" };
    public ObservableCollection<string> FuelOptions { get; } = new() { "All", "Positive", "Negative" };

    public ObservableCollection<AuditRowVm> AuditRows { get; } = new();

    private double ImpactPct
    {
        get
        {
            var text = ImpactText.Trim().EndsWith("%") ? ImpactText.Trim()[..^1] : ImpactText.Trim();
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 50;
        }
    }

    private static string MonthKey(string option) => option == "All" ? "all" : option[..2];

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Loading audit data...";
        try
        {
            _snapshot = await Task.Run(() => _reader.Read(ImpactPct));
            if (FromDate is null && _snapshot.Freight.Count > 0)
            {
                FromDate = _snapshot.Freight[0].Date.ToDateTime(TimeOnly.MinValue);
                ToDate = _snapshot.Freight[^1].Date.ToDateTime(TimeOnly.MinValue);
            }

            // Get latest HSD rate with carry-forward (for KPI strip)
            var dailyReport = await Task.Run(() => _dailyReader.ReadWithCarryForwardToToday(1));
            _latestHsdFromDaily = dailyReport.LatestDiesel;

            PopulateKpisAndTrail();
            RebuildAuditRows();
            StatusMessage = _snapshot.Freight.Count > 0
                ? $"{_snapshot.Freight.Count} freight revisions, {_snapshot.Hsd.Count} HSD rows — formula impact {ImpactPct:0.##}%"
                : "No data — import the approved workbook from the Dashboard";
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Date wise Impact load", ex);
            StatusMessage = "Load failed — details in error_log.txt";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private double? _latestHsdFromDaily;

    [RelayCommand]
    private async Task ReloadAsync()
    {
        FromDate = FromDate; // no-op keep
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Recalculating...";
        try
        {
            _snapshot = await Task.Run(() => _reader.Read(ImpactPct));
            PopulateKpisAndTrail();
            RebuildAuditRows();
        }
        catch (Exception ex)
        {
            _errorLog.Error("Date wise Impact reload", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ResetFiltersAsync()
    {
        // Web resetAll: filters reset + impact 50 — data kabhi nahi badalta.
        FromDate = _snapshot.Freight.Count > 0 ? _snapshot.Freight[0].Date.ToDateTime(TimeOnly.MinValue) : null;
        ToDate = _snapshot.Freight.Count > 0 ? _snapshot.Freight[^1].Date.ToDateTime(TimeOnly.MinValue) : null;
        SelectedMonth = "All";
        SelectedStatus = "All";
        SelectedFuel = "All";
        ImpactText = "50";
        await ReloadAsync();
    }

    [RelayCommand]
    private void FiltersChanged() => RebuildAuditRows();

    [RelayCommand]
    private async Task ImpactChangedAsync() => await ReloadAsync();

    private void PopulateKpisAndTrail()
    {
        KpiLatestFreight = _snapshot.LatestFreight is double lf ? WtFmt.Money(lf) : "—";
        // Use latest HSD with carry-forward (from DailyImpactReader)
        KpiLatestHsd = _latestHsdFromDaily is double lh ? WtFmt.Money(lh) : (_snapshot.LatestHsd is double lh2 ? WtFmt.Money(lh2) : "—");
        KpiRecommended = _snapshot.RecommendedFreight is double rf ? WtFmt.Money(rf) : "—";
        KpiAdjustment = _snapshot.AdjustmentVsCurrent is double ad
            ? (ad >= 0 ? "+Rs " : "-Rs ") + Math.Abs(ad).ToString("N2", CultureInfo.InvariantCulture)
            : "—";

        TrailRows.Clear();
        if (_snapshot.BaselineDate is null)
        {
            TrailSubtitle = "Add at least one freight entry from the Calculator to start tracking recommendations.";
            return;
        }

        TrailSubtitle = $"Baseline: {WtFmt.Money(_snapshot.BaselineFreight ?? 0)} effective " +
                        $"{WtFmt.Iso(_snapshot.BaselineDate.Value)}, set against HSD " +
                        $"{(_snapshot.BaselineHsdRef ?? 0).ToString("0.00", CultureInfo.InvariantCulture)}. " +
                        $"Every HSD rate logged after this date is projected forward using the same " +
                        $"{ImpactPct:0}% impact.";

        foreach (var r in _snapshot.Trail)
        {
            TrailRows.Add(new TrailRowVm
            {
                Date = WtFmt.Iso(r.Date),
                CurrentHsd = WtFmt.Num(r.CurrentHsd),
                ChangePct = WtFmt.Pc(r.ChangePct),
                ChangePctNegative = r.ChangePct < 0,
                Recommended = WtFmt.Money(r.Recommended),
            });
        }
    }

    /// <summary>Web computeAuditRows + render() ka port — filters sirf display badalte hain.</summary>
    private void RebuildAuditRows()
    {
        AuditRows.Clear();
        var from = FromDate is DateTime fd ? (DateOnly?)DateOnly.FromDateTime(fd) : null;
        var to = ToDate is DateTime td ? (DateOnly?)DateOnly.FromDateTime(td) : null;
        var month = MonthKey(SelectedMonth);
        var status = SelectedStatus;
        var fuel = SelectedFuel;
        var impact = ImpactPct;

        var rows = new List<AuditRow>();
        foreach (var f in _snapshot.Freight)
        {
            if (from is not null && f.Date < from) continue;
            if (to is not null && f.Date > to) continue;
            rows.Add(AuditEngine.Build(f, impact));
        }

        if (month != "all") rows.RemoveAll(r => r.Date.Month.ToString("00", CultureInfo.InvariantCulture) != month);
        if (status != "All") rows.RemoveAll(r => r.Status != status);
        if (fuel != "All") rows.RemoveAll(r => r.HsdPct is null || (fuel == "Positive" ? r.HsdPct >= 0 : r.HsdPct < 0));
        rows.Sort((a, b) => a.Date.CompareTo(b.Date));

        foreach (var r in rows)
        {
            if (r.Status == "Basis Pending")
            {
                AuditRows.Add(new AuditRowVm
                {
                    Date = WtFmt.Iso(r.Date),
                    BasisLabel = "Pending",
                    IsPending = true,
                    PendingText = $"Actual freight {WtFmt.Money(r.ActualFreight)} · {r.Note}",
                    Status = r.Status,
                    Note = "Enter the actual HSD revision basis before judging formula compliance.",
                    RowDate = r.Date,
                });
                continue;
            }

            var diff = r.HsdDiff ?? 0;
            var hp = r.HsdPct ?? 0;
            var variance = r.VariancePp ?? 0;
            AuditRows.Add(new AuditRowVm
            {
                Date = WtFmt.Iso(r.Date),
                BasisLabel = r.BasisLabel,
                OldHsd = (r.OldHsd ?? 0).ToString("0.00", CultureInfo.InvariantCulture),
                CurrentHsd = (r.NewHsd ?? 0).ToString("0.00", CultureInfo.InvariantCulture),
                HsdDiff = (diff >= 0 ? "+" : "") + diff.ToString("0.00", CultureInfo.InvariantCulture),
                HsdDiffNegative = diff < 0,
                HsdPct = WtFmt.Pc(hp),
                HsdPctNegative = hp < 0,
                OldFreight = r.OldFreight is double o ? WtFmt.Money(o) : "—",
                ImpactPct = WtFmt.Pc(r.ExpectedPct ?? 0),
                ExpectedIncDec = WtFmt.Money(r.ExpectedIncDec ?? 0),
                ExpectedNewFreight = WtFmt.Money(r.ExpectedNewFreight ?? 0),
                ActualFreight = WtFmt.Money(r.ActualFreight),
                ActualIncDec = r.ActualIncDec is double ai ? WtFmt.Money(ai) : "—",
                ActualPct = r.ActualPct is double ap ? WtFmt.Pc(ap) : "—",
                VariancePp = WtFmt.Pc(variance),
                VarianceNegative = variance < 0,
                Status = r.Status,
                Note = r.Note,
                RowDate = r.Date,
            });
        }
    }

    /// <summary>Web editAuditRow — values Calculator me load hoti hain (fresh entry ke liye reference).</summary>
    [RelayCommand]
    private void EditRow(AuditRowVm row)
    {
        if (row.IsPending)
        {
            // Pending row: sirf freight values load hoti hain, basis khali (user bharega).
            var pendingFreight = _snapshot.Freight.FirstOrDefault(f => f.Date == row.RowDate);
            _draftHolder.Set(new CalculatorDraft
            {
                EffectiveDate = row.RowDate,
                OldFreight = pendingFreight?.OldFreight,
                ActualFreight = pendingFreight?.NewFreight,
                ImpactPct = ImpactPct,
            });
        }
        else
        {
            var item = _snapshot.Freight.FirstOrDefault(f => f.Date == row.RowDate);
            _draftHolder.Set(new CalculatorDraft
            {
                EffectiveDate = row.RowDate,
                OldFreight = item?.OldFreight,
                ActualFreight = item?.NewFreight,
                OldDate = item?.Basis?.OldDate,
                NewDate = item?.Basis?.NewDate,
                OldHsd = item?.Basis?.OldHsd,
                NewHsd = item?.Basis?.NewHsd,
                ImpactPct = ImpactPct,
            });
        }

        _navigation.RequestMenu("Calculator");
        ShowSaveStatus($"Loaded {WtFmt.Iso(row.RowDate)} for reference — change values & click Save to add a fresh entry");
    }

    /// <summary>Web deleteAuditRow — confirm ke baad freight row (basis sath) remove. DB me soft-delete.</summary>
    [RelayCommand]
    private async Task DeleteRowAsync(AuditRowVm row)
    {
        var confirm = System.Windows.MessageBox.Show(
            $"Delete this freight entry ({WtFmt.Iso(row.RowDate)})? Its HSD basis travels with it and will be removed too.",
            "BGL Freight Rate Control",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            await Task.Run(() => _writer.DeleteFreight(row.RowDate));
            ShowSaveStatus($"Deleted {WtFmt.Iso(row.RowDate)}");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight delete", ex);
            ShowSaveStatus("Delete failed — details error_log.txt me");
        }
    }

    /// <summary>Web exportCSV — Date wise Impact table, BOM + quoting, Save As dialog (handover §6.1).</summary>
    [RelayCommand]
    private void ExportCsv()
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export Date wise Impact (CSV)",
                FileName = "Bridgeline_Freight_Rate_Control.csv",
                Filter = "CSV file|*.csv",
            };
            if (dialog.ShowDialog() != true) return;

            var impact = ImpactPct;
            var rows = new List<string[]>
            {
                new[] { "Date wise Freight Impact" },
                new[] { "Freight Date", "HSD Basis", "Old HSD", "Current HSD", "HSD Diff", "HSD %", "Old Freight",
                        "Expected %", "Expected Inc/Dec", "Expected New Freight", "Actual Freight", "Actual %",
                        "Variance pp", "Status", "Recommendation" },
            };
            foreach (var f in _snapshot.Freight)
            {
                var b = f.Basis;
                if (b is null)
                {
                    rows.Add(new[] { WtFmt.Iso(f.Date), "Pending", "", "", "", "",
                        f.OldFreight?.ToString(CultureInfo.InvariantCulture) ?? "", "", "", "",
                        f.NewFreight.ToString(CultureInfo.InvariantCulture), "", "", "Basis Pending", SanitizeTextCell(f.Note) });
                }
                else
                {
                    var hp = b.Pct;
                    var ep = hp * impact;
                    var er = (f.OldFreight ?? 0) * ep / 100.0;
                    var actual = f.NewFreight - (f.OldFreight ?? 0);
                    var ap = f.OldFreight is > 0 ? actual / f.OldFreight.Value * 100.0 : 0.0;
                    rows.Add(new[]
                    {
                        WtFmt.Iso(f.Date), SanitizeTextCell(b.Label),
                        b.OldHsd.ToString(CultureInfo.InvariantCulture), b.NewHsd.ToString(CultureInfo.InvariantCulture),
                        (b.NewHsd - b.OldHsd).ToString(CultureInfo.InvariantCulture), hp.ToString(CultureInfo.InvariantCulture),
                        (f.OldFreight ?? 0).ToString(CultureInfo.InvariantCulture), ep.ToString(CultureInfo.InvariantCulture),
                        er.ToString(CultureInfo.InvariantCulture), ((f.OldFreight ?? 0) + er).ToString(CultureInfo.InvariantCulture),
                        f.NewFreight.ToString(CultureInfo.InvariantCulture), ap.ToString(CultureInfo.InvariantCulture),
                        (ap - ep).ToString(CultureInfo.InvariantCulture), AuditEngine.Classify(ap, ep), SanitizeTextCell(f.Note),
                    });
                }
            }

            var csv = string.Join("\n", rows.Select(r => string.Join(",",
                r.Select(v => NeedsQuote(v) ? Quote(v) : v))));
            File.WriteAllText(dialog.FileName, "\uFEFF" + csv, new UTF8Encoding(true));
            ShowSaveStatus("CSV downloaded ✓");
            _errorLog.Info("CSV export", dialog.FileName);
        }
        catch (Exception ex)
        {
            _errorLog.Error("CSV export", ex);
            ShowSaveStatus("CSV export failed");
        }
    }

    /// <summary>CSV formula injection guard (TEXT cells only): = + - @ tab CR se shuru hone par single-quote prefix.
    /// Numeric columns is helper se guzarte nahi — negative numbers normal rehte hain.</summary>
    internal static string SanitizeTextCell(string v)
    {
        if (string.IsNullOrEmpty(v)) return v;
        return v[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + v : v;
    }

    private static bool NeedsQuote(string v) => v.Contains('"') || v.Contains(',') || v.Contains('\n');

    private static string Quote(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";

    private async void ShowSaveStatus(string message)
    {
        SaveStatus = message;
        await Task.Delay(3200);
        if (SaveStatus == message) SaveStatus = "";
    }
}
