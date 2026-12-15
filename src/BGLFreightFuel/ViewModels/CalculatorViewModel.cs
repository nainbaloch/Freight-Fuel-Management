using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Navigation;

namespace BGLFreightFuel.ViewModels;

/// <summary>Source-sheet (print-style) row kind — web CSS classes ka barabar.</summary>
public enum SourceRowKind
{
    Title,        // "BGL Freight impact" — green bar
    Effective,    // yellow bar + red date
    MainTitle,    // "Diesel Price impact on Freight"
    Header,       // Description | Value header
    Normal,       // plain row
    Accent,       // orange value
    Black,        // black background row
}

public class SourceSheetRowVm
{
    public SourceRowKind Kind { get; init; }
    public string Desc { get; init; } = "";
    public string DescLink { get; init; } = "";
    public string Value { get; init; } = "";
}

public enum DetailKind { Normal, Green, Orange, Red, Separator }

public class DetailRowVm
{
    public DetailKind Kind { get; init; }
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

/// <summary>
/// HSD → freight calculator — web menu 4 ka exact WPF port: 6-step full-precision
/// calculation, rounded source-sheet + exact detail panel, append-only Save,
/// Old HSD date auto-fill lookup, Edit-draft consumption.
/// Formulas (web calculate()): d=n-o; p=d/o×100; imp=p×i; er=f×imp/100; en=f+er;
/// diff=a-en; freightIncRounded=round(er); newRetail=round(f+freightIncRounded).
/// </summary>
public partial class CalculatorViewModel : ViewModelBase
{
    private readonly IFreightAuditReader _reader;
    private readonly ICalculatorEntryWriter _writer;
    private readonly IErrorLogService _errorLog;
    private readonly ICalculatorDraftHolder _draftHolder;

    public CalculatorViewModel(
        IFreightAuditReader reader,
        ICalculatorEntryWriter writer,
        IErrorLogService errorLog,
        ICalculatorDraftHolder draftHolder)
    {
        _reader = reader;
        _writer = writer;
        _errorLog = errorLog;
        _draftHolder = draftHolder;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _saveStatus = "";

    // Inputs (web fields — empty start, impact 50)
    [ObservableProperty] private DateTime? _oldDate;
    [ObservableProperty] private string _oldHsd = "";
    [ObservableProperty] private DateTime? _newDate;
    [ObservableProperty] private string _currentHsd = "";
    [ObservableProperty] private DateTime? _effectiveDate;
    [ObservableProperty] private string _oldFreight = "";
    [ObservableProperty] private string _impactPct = "50";
    [ObservableProperty] private string _actualFreight = "";

    // KPI strip
    [ObservableProperty] private string _kpiDiff = "—";
    [ObservableProperty] private string _kpiPct = "—";
    [ObservableProperty] private string _kpiImpact = "—";
    [ObservableProperty] private string _kpiExpected = "—";

    // Results
    public ObservableCollection<SourceSheetRowVm> SourceRows { get; } = new();
    public ObservableCollection<DetailRowVm> DetailRows { get; } = new();

    [ObservableProperty] private bool _hasResult;

    private static bool TryNum(string? text, out double value) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Fuel menu se link (user directive: jo date select karo us ka rate Calculator me aa jaye):
    /// Old HSD date → us se PEHLE ke din ka effective rate (rate before the change);
    /// Current HSD date → us din ka effective rate. Koi rate na mile to manually typed value preserved.
    /// </summary>
    partial void OnOldDateChanged(DateTime? value)
    {
        if (value is null) return;
        try
        {
            var rate = _reader.EffectiveRateOn(DateOnly.FromDateTime(value.Value).AddDays(-1));
            if (rate is not null)
            {
                OldHsd = rate.Value.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex)
        {
            _errorLog.Error("Calculator HSD lookup", ex);
        }
        Calculate();
    }

    partial void OnNewDateChanged(DateTime? value)
    {
        if (value is null) return;
        try
        {
            var rate = _reader.EffectiveRateOn(DateOnly.FromDateTime(value.Value));
            if (rate is not null)
            {
                CurrentHsd = rate.Value.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex)
        {
            _errorLog.Error("Calculator HSD lookup", ex);
        }
        Calculate();
    }

    partial void OnCurrentHsdChanged(string value) => Calculate();
    partial void OnOldHsdChanged(string value) => Calculate();
    partial void OnOldFreightChanged(string value) => Calculate();
    partial void OnImpactPctChanged(string value) => Calculate();
    partial void OnActualFreightChanged(string value) => Calculate();

    [RelayCommand]
    private void Calculate()
    {
        SourceRows.Clear();
        DetailRows.Clear();

        var okOld = TryNum(OldHsd, out var o);
        var okNew = TryNum(CurrentHsd, out var n);
        var okFreight = TryNum(OldFreight, out var f);
        var impact = TryNum(ImpactPct, out var impactRaw) ? impactRaw : 50;
        var hasActual = TryNum(ActualFreight, out var a);

        if (!okOld || !okNew || !okFreight || o == 0 || n == 0 || f == 0)
        {
            HasResult = false;
            KpiDiff = KpiPct = KpiImpact = KpiExpected = "—";
            SourceRows.Add(new SourceSheetRowVm
            {
                Kind = SourceRowKind.Normal,
                Desc = "Fill Old HSD, Current HSD and Old Freight above, then click Calculate.",
            });
            DetailRows.Add(new DetailRowVm { Kind = DetailKind.Normal, Label = "No calculation yet." });
            return;
        }

        // Web calculate() — exact formula chain, full precision.
        var i = impact / 100.0;
        var d = n - o;
        var p = d / o * 100.0;
        var imp = p * i;
        var er = f * imp / 100.0;
        var en = f + er;
        var diff = hasActual ? a - en : 0;

        KpiDiff = (d >= 0 ? "+" : "") + d.ToString("0.00", CultureInfo.InvariantCulture);
        KpiPct = WtFmt.Pc(p);
        KpiImpact = WtFmt.Pc(imp);
        KpiExpected = WtFmt.Money(en);

        var freightIncRounded = (long)Math.Round(er, 0, MidpointRounding.AwayFromZero);
        var newRetail = (long)Math.Round(f + freightIncRounded, 0, MidpointRounding.AwayFromZero);

        HasResult = true;

        // Source-sheet (web calcSourceResult — rounded, screenshot style)
        SourceRows.Add(new SourceSheetRowVm { Kind = SourceRowKind.Title, Desc = "BGL Freight impact" });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Effective,
            Desc = "New FREIGHT EFFECTIVE FROM",
            Value = EffectiveDate is DateTime ed ? WtFmt.Date(DateOnly.FromDateTime(ed)) : "—",
        });
        SourceRows.Add(new SourceSheetRowVm { Kind = SourceRowKind.MainTitle, Desc = "Diesel Price impact on Freight" });
        SourceRows.Add(new SourceSheetRowVm { Kind = SourceRowKind.Header, Desc = "Description", Value = "Value" });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Normal,
            Desc = "Old Diesel Price",
            DescLink = $"{(OldDate is DateTime od ? WtFmt.Date(DateOnly.FromDateTime(od)) : "—")}  PKR/LTR",
            Value = o.ToString("0.00", CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Normal,
            Desc = "Diesel Increase (PKR/Ltr)",
            Value = d.ToString("0.00", CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Normal,
            Desc = "New Diesel Price",
            DescLink = $"{(NewDate is DateTime nd ? WtFmt.Date(DateOnly.FromDateTime(nd)) : "—")}  PKR /LTR",
            Value = n.ToString("0.00", CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Accent,
            Desc = "% Increase in Diesel Price",
            Value = p.ToString("0.00", CultureInfo.InvariantCulture) + "%",
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Accent,
            Desc = $"Impact Transferred ({impact:0}%)",
            Value = Math.Round(imp, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "%",
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Normal,
            Desc = "Old Rates (before change in fuel price)",
            Value = Math.Round(f, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Accent,
            Desc = $"Freight Increase ({Math.Round(imp, 0, MidpointRounding.AwayFromZero)}%)",
            Value = freightIncRounded.ToString(CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Black,
            Desc = "New Retail Freight",
            Value = newRetail.ToString(CultureInfo.InvariantCulture),
        });
        SourceRows.Add(new SourceSheetRowVm
        {
            Kind = SourceRowKind.Black,
            Desc = "MLCF Announcement rate",
            Value = hasActual ? Math.Round(a, 0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) : "—",
        });

        // Detail panel (web calcResult — exact values)
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Normal, Label = "Old HSD:", Value = WtFmt.Money(o) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Normal, Label = "Current HSD:", Value = WtFmt.Money(n) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Green, Label = "HSD Difference:", Value = WtFmt.Money(d) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Separator });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Orange, Label = "HSD Change:", Value = WtFmt.Pc(p) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Orange, Label = "50% Impact:", Value = WtFmt.Pc(imp) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Separator });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Green, Label = "Expected Freight INC/DEC:", Value = WtFmt.Money(er) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Green, Label = "Expected New Freight:", Value = WtFmt.Money(en) });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Separator });
        DetailRows.Add(new DetailRowVm
        {
            Kind = DetailKind.Normal,
            Label = "Actual Freight:",
            Value = hasActual ? WtFmt.Money(a) : "—",
        });
        DetailRows.Add(new DetailRowVm { Kind = DetailKind.Separator });
        DetailRows.Add(new DetailRowVm
        {
            // Sign rule (BUSINESS_RULES Step 6 + Daily Impact / Freight Impact jaisa):
            // Actual - Expected. Negative = shortfall (RED), positive = excess received (GREEN).
            Kind = !hasActual || diff == 0 ? DetailKind.Normal : diff < 0 ? DetailKind.Red : DetailKind.Green,
            Label = "Actual vs Expected Difference:",
            Value = hasActual ? WtFmt.Money(diff) : "—",
        });
    }

    /// <summary>Web consumeDraft — Edit se aayi values load + calculate + reference status.</summary>
    [RelayCommand]
    private void PageLoaded()
    {
        var draft = _draftHolder.Consume();
        if (draft is not null)
        {
            EffectiveDate = draft.EffectiveDate?.ToDateTime(TimeOnly.MinValue);
            OldDate = draft.OldDate?.ToDateTime(TimeOnly.MinValue);
            NewDate = draft.NewDate?.ToDateTime(TimeOnly.MinValue);
            OldHsd = draft.OldHsd?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
            CurrentHsd = draft.NewHsd?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
            OldFreight = draft.OldFreight?.ToString("0", CultureInfo.InvariantCulture) ?? "";
            ActualFreight = draft.ActualFreight?.ToString("0", CultureInfo.InvariantCulture) ?? "";
            ImpactPct = (draft.ImpactPct ?? 50).ToString("0", CultureInfo.InvariantCulture);
            Calculate();
            ShowSaveStatus("Loaded for reference — change values & Save to add a fresh entry");
        }
        else if (SourceRows.Count == 0)
        {
            Calculate();
        }
    }

    /// <summary>Web saveCalculatorToData — validate → append (freight basis ke sath + HSD row).</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;

        if (EffectiveDate is null || OldDate is null || NewDate is null
            || !TryNum(OldHsd, out var oldH) || !TryNum(CurrentHsd, out var newH)
            || !TryNum(OldFreight, out var oldFreight) || !TryNum(ActualFreight, out var actualFreight)
            || !TryNum(ImpactPct, out var impact))
        {
            System.Windows.MessageBox.Show(
                "Please fill Old HSD date, Current HSD date, Freight effective date, Old freight and Actual freight before saving.",
                "BGL Freight Rate Control",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }

        IsBusy = true;
        BusyMessage = "Saving entry...";
        try
        {
            var entry = new CalculatorEntry
            {
                EffectiveDate = DateOnly.FromDateTime(EffectiveDate.Value),
                OldDate = DateOnly.FromDateTime(OldDate.Value),
                NewDate = DateOnly.FromDateTime(NewDate.Value),
                OldHsd = oldH,
                NewHsd = newH,
                OldFreight = oldFreight,
                ActualFreight = actualFreight,
                ImpactPct = impact,
            };
            var message = await Task.Run(() => _writer.Save(entry));
            ShowSaveStatus(message);
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Calculator save", ex);
            ShowSaveStatus("Save failed — details error_log.txt me");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async void ShowSaveStatus(string message)
    {
        SaveStatus = message;
        await Task.Delay(3200);
        if (SaveStatus == message) SaveStatus = "";
    }
}
