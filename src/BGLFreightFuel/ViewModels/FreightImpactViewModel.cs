using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Documents;
using BGLFreightFuel.Models;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.FreightImpact;
using BGLFreightFuel.Services.Printing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BGLFreightFuel.ViewModels;

/// <summary>
/// Freight Impact menu: Excel import -> data checks -> mahine ki report -> PDF jaisa preview -> Print / Save PDF.
/// Excel padhna aur hisaab Task.Run par (UI freeze nahi), document banana UI thread par.
/// Import session tak hi rehta hai (database me save nahi hota) — Excel file kabhi change nahi hoti.
/// </summary>
public partial class FreightImpactViewModel : ViewModelBase
{
    public static IReadOnlyList<string> PageSizeChoices { get; } = new[] { "A4 Landscape", "A3 Landscape" };

    private readonly IFreightImpactService _service;
    private readonly IFreightImpactPrintService _print;
    private readonly IErrorLogService _errorLog;
    private readonly Func<string?> _pathProvider;
    private readonly Func<FlowDocument, string, bool, FreightImpactPageSize, bool> _printer;

    private FreightImpactImport? _import;
    private bool _populating;
    private bool _initialized;

    public FreightImpactViewModel(
        IFreightImpactService service,
        IFreightImpactPrintService print,
        IErrorLogService errorLog,
        Func<string?>? pathProvider = null,
        Func<FlowDocument, string, bool, FreightImpactPageSize, bool>? printer = null)
    {
        _service = service;
        _print = print;
        _errorLog = errorLog;
        _pathProvider = pathProvider ?? DefaultPathProvider;
        _printer = printer ?? FlowDocumentPrinter.Print;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Rozana tonnage Add Tonnage se likhein — ya Excel import karein (Truck #, Qty, TLA DateTime, Freight)";
    [ObservableProperty] private string _fileName = "Koi file import nahi hui";
    [ObservableProperty] private double _zoomPercent = 100;
    [ObservableProperty] private bool _showSplit;
    [ObservableProperty] private string _selectedPageSize = PageSizeChoices[0];
    [ObservableProperty] private FreightImpactMonth? _selectedMonth;
    [ObservableProperty] private FlowDocument? _previewDocument;
    // ----- Add Tonnage form (rozana manual entry — DB freight_impact_days me save) -----
    [ObservableProperty] private DateTime? _entryDate;
    [ObservableProperty] private string _entryTons = "";
    [ObservableProperty] private string _entryTrips = "";
    [ObservableProperty] private string _entryError = "";
    // Trips PDF me tabhi dikhti hain jab ye tick ho (trips data phir bhi save hota hai)
    [ObservableProperty] private bool _showTrips;

    partial void OnShowTripsChanged(bool value) => RefreshPreview();

    // Edit mode: saved entry ke Edit par form bharta hai, Save ki jagah Update
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    private long? _entryEditId;

    public bool IsEditing => EntryEditId.HasValue;

    [ObservableProperty] private string _entrySaveLabel = "Save Tonnage";

    partial void OnEntryEditIdChanged(long? value) => EntrySaveLabel = value.HasValue ? "Update Tonnage" : "Save Tonnage";

    public ObservableCollection<SavedEntryRowVm> SavedEntries { get; } = new();

    public sealed class SavedEntryRowVm
    {
        public long Id { get; init; }
        public string Date { get; init; } = "";
        public string Tons { get; init; } = "";
        public string Trips { get; init; } = "—";
        // Edit ke liye raw values (form me load hote hain)
        public DateOnly RawDate { get; init; }
        public double RawTons { get; init; }
        public int? RawTrips { get; init; }
    }

    private static double? ParseNumF(string? text) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    [RelayCommand]
    private async Task SaveEntryAsync()
    {
        EntryError = "";
        if (EntryDate is null) { EntryError = "Date zaroori hai."; return; }
        var tons = ParseNumF(EntryTons);
        if (tons is null || tons <= 0) { EntryError = "Ton (MT) valid positive number honi chahiye."; return; }
        var trips = ParseNumF(EntryTrips);
        IsBusy = true;
        BusyMessage = "Saving tonnage entry...";
        try
        {
            var date = DateOnly.FromDateTime(EntryDate.Value);
            var tripVal = trips.HasValue ? (int?)Convert.ToInt32(trips.Value) : null;
            if (EntryEditId.HasValue)
            {
                var editId = EntryEditId.Value;
                await Task.Run(() => _service.UpdateDayEntry(editId, date, tons.Value, tripVal));
                EntryEditId = null;
                EntryDate = null;
            }
            else
            {
                await Task.Run(() => _service.SaveDayEntry(date, tons.Value, tripVal));
            }
            EntryTons = "";
            EntryTrips = "";
            await LoadSavedAsync();
            await RefreshMonthsAsync(date);
            StatusMessage = EntryEditId.HasValue
                ? $"{date:dd-MMM-yyyy} ki entry update ho gayi"
                : $"{date:dd-MMM-yyyy} ki tonnage save ho gayi — neeche report me shamil";
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight Impact save entry", ex);
            EntryError = "Save fail hua: " + ex.Message;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void EditEntry(SavedEntryRowVm row)
    {
        EntryEditId = row.Id;
        EntryDate = row.RawDate.ToDateTime(TimeOnly.MinValue);
        EntryTons = row.RawTons.ToString("0.##", CultureInfo.InvariantCulture);
        EntryTrips = row.RawTrips.HasValue ? row.RawTrips.Value.ToString(CultureInfo.InvariantCulture) : "";
        EntryError = "";
        StatusMessage = $"{row.Date} ki entry edit ho rahi hai — badal kar Update Tonnage dabayein";
    }

    [RelayCommand]
    private void CancelEdit()
    {
        EntryEditId = null;
        EntryDate = null;
        EntryTons = "";
        EntryTrips = "";
        EntryError = "";
    }

    [RelayCommand]
    private async Task LoadSavedAsync()
    {
        try
        {
            var saved = await Task.Run(() => _service.GetSavedEntries());
            SavedEntries.Clear();
            foreach (var sv in saved.OrderByDescending(e => e.Date))
                SavedEntries.Add(new SavedEntryRowVm
                {
                    Id = sv.Id,
                    Date = sv.Date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
                    Tons = sv.Tons.ToString("N0", CultureInfo.InvariantCulture),
                    Trips = sv.Trips.HasValue ? sv.Trips.Value.ToString(CultureInfo.InvariantCulture) : "—",
                    RawDate = sv.Date,
                    RawTons = sv.Tons,
                    RawTrips = sv.Trips,
                });
        }
        catch (Exception ex) { _errorLog.Error("Freight Impact saved entries load", ex); }
    }

    [RelayCommand]
    private async Task DeleteEntryAsync(SavedEntryRowVm row)
    {
        try
        {
            await Task.Run(() => _service.DeleteDayEntry(row.Id));
            await LoadSavedAsync();
            StatusMessage = "Entry delete ho gayi";
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight Impact delete entry", ex);
            StatusMessage = "Delete fail hua — details error_log.txt me";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(SplitAvailable))]
    private FreightImpactReport? _report;

    public ObservableCollection<FreightImpactMonth> Months { get; } = new();

    /// <summary>Import ke data-quality notes (rows padhi, skip, zero Qty, duplicate jaisi rows...).</summary>
    public ObservableCollection<string> ImportNotes { get; } = new();

    public bool HasReport => Report is not null;

    public bool IsEmpty => Report is null;

    public bool SplitAvailable => Report?.SplitAvailable == true;

    private FreightImpactLayout Layout =>
        ShowSplit ? FreightImpactLayout.MarketRetailSplit : FreightImpactLayout.Combined;

    private FreightImpactPageSize PageSize =>
        SelectedPageSize == PageSizeChoices[1] ? FreightImpactPageSize.A3Landscape : FreightImpactPageSize.A4Landscape;

    public static string? DefaultPathProvider()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Excel file (Truck #, Qty, TLA DateTime, Freight)",
            Filter = "Excel Workbook|*.xlsx;*.xlsm",
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    partial void OnShowSplitChanged(bool value) => RefreshPreview();

    partial void OnSelectedPageSizeChanged(string value) => RefreshPreview();

    partial void OnSelectedMonthChanged(FreightImpactMonth? value)
    {
        if (_populating || value is null)
        {
            return;
        }

        _ = RebuildAsync();
    }

    // =====================================================================
    // Commands
    // =====================================================================

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (IsBusy) return;

        var path = _pathProvider();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        IsBusy = true;
        BusyMessage = $"Reading {Path.GetFileName(path)}...";
        try
        {
            var import = await Task.Run(() => _service.ReadWorkbook(path));
            FileName = import.FileName;
            ImportNotes.Clear();

            if (!import.Success)
            {
                _import = null;
                Report = null;
                PreviewDocument = null;
                Months.Clear();
                StatusMessage = "Import failed — " + (import.Error ?? "data nahi mila");
                ImportNotes.Add(import.Error ?? "Data nahi mila.");
                _errorLog.Error("Freight Impact import", new InvalidOperationException(import.Error ?? "unknown"));
                return;
            }

            _import = import;
            var months = _service.GetMonths(import);

            _populating = true;
            try
            {
                Months.Clear();
                foreach (var m in months) Months.Add(m);
                SelectedMonth = months.OrderByDescending(m => m.RowCount).First();
            }
            finally
            {
                _populating = false;
            }

            ImportNotes.Add($"{import.RowsRead} rows padhi — {import.Rows.Count} valid, {import.RowsSkipped} skip.");
            ImportNotes.Add($"{months.Count} mahina(e) file me: {string.Join(", ", months.Select(m => $"{m.Label}"))}");
            foreach (var warning in import.Warnings) ImportNotes.Add("⚠ " + warning);

            BusyMessage = "Calculating freight impact...";
            await BuildCoreAsync();
            _errorLog.Info("Freight Impact import", $"{import.FileName}: {import.Rows.Count} rows");
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Freight Impact import", ex);
            StatusMessage = "Import error — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Print() => PrintCore(saveAsPdf: false);

    [RelayCommand]
    private void SavePdf() => PrintCore(saveAsPdf: true);

    private void PrintCore(bool saveAsPdf)
    {
        if (Report is null)
        {
            StatusMessage = "Pehle Excel file import karein";
            return;
        }

        try
        {
            // Naya document: preview wala document viewer me hai, usay print ke liye touch nahi karte.
            var document = _print.Build(Report, Layout, PageSize, ShowTrips);
            var title = $"BGL Freight Impact {Report.MonthLabel}";
            var sent = _printer(document, title, saveAsPdf, PageSize);
            StatusMessage = !sent
                ? "Print cancel / PDF printer nahi mila"
                : saveAsPdf
                    ? "PDF ke liye bhej diya — Windows ki Save As window me file ka naam dein"
                    : "Print job bhej di gayi";
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight Impact print", ex);
            StatusMessage = "Print failed — details error_log.txt me";
        }
    }

    // =====================================================================
    // Report build
    // =====================================================================

    private async Task RebuildAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Calculating freight impact...";
        try
        {
            await BuildCoreAsync();
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Freight Impact build", ex);
            StatusMessage = "Report build failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task BuildCoreAsync()
    {
        var month = SelectedMonth;
        if (month is null)
        {
            return;
        }

        // Excel import ke bagair bhi build hoti hai — sirf manual entries (DB) se report.
        var import = _import ?? new FreightImpactImport { FileName = "Manual entries" };
        var report = await Task.Run(() => _service.Build(import, month.Year, month.Month));
        Report = report;
        RefreshPreview();

        var inv = CultureInfo.InvariantCulture;
        var text = $"{report.MonthLabel}: {report.Trips} trips, {report.Tons.ToString("N0", inv)} MT — " +
                   $"Actual Rs {report.ActualAmount.ToString("N0", inv)}, Expected Rs {report.ExpectedAmount.ToString("N0", inv)}, " +
                   $"Difference Rs {report.Difference.ToString("N0", inv)}";
        if (report.MissingHsdDates.Count > 0)
        {
            text += $" — ⚠ {report.MissingHsdDates.Count} din ka HSD rate database me nahi (Fuel / Diesel menu me PSO sync / import karein)";
        }

        StatusMessage = text;
    }

    /// <summary>
    /// Month dropdown = Excel import ke mahine + manual entries ke mahine (dedupe).
    /// selectDate diya ho to us mahina select karta hai (jo rebuild trigger karta hai),
    /// warna agar pehle se koi month select hai to wahi rebuild.
    /// </summary>
    private async Task RefreshMonthsAsync(DateOnly? selectDate)
    {
        var importMonths = _import is null
            ? Array.Empty<FreightImpactMonth>()
            : _service.GetMonths(_import);
        var savedMonths = await Task.Run(() => _service.GetSavedMonths());
        var combined = importMonths
            .Concat(savedMonths.Where(sm => !importMonths.Any(im => im.Year == sm.Year && im.Month == sm.Month)))
            .OrderBy(m => m.Year).ThenBy(m => m.Month)
            .ToList();

        _populating = true;
        try
        {
            Months.Clear();
            foreach (var m in combined) Months.Add(m);
        }
        finally
        {
            _populating = false;
        }

        var target = selectDate.HasValue
            ? combined.FirstOrDefault(m => m.Year == selectDate.Value.Year && m.Month == selectDate.Value.Month)
            : null;
        // Pehli dafa (koi selection nahi) sab se naya mahina khud select — report foran dikhe
        if (target is null && SelectedMonth is null && combined.Count > 0)
        {
            target = combined.OrderByDescending(m => (m.Year, m.Month)).First();
        }
        if (target is not null && (SelectedMonth?.Year != target.Year || SelectedMonth?.Month != target.Month))
        {
            SelectedMonth = target; // OnSelectedMonthChanged -> RebuildAsync
        }
        else
        {
            await RebuildAsync();
        }
    }

    /// <summary>Menu khulte hi saved entries + months load (bina Excel ke bhi report dikhe).</summary>
    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        await LoadSavedAsync();
        await RefreshMonthsAsync(null);
    }

    private void RefreshPreview()
    {
        PreviewDocument = Report is null ? null : _print.Build(Report, Layout, PageSize, ShowTrips);
    }
}
