using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.ViewModels;

public class FreightHistoryRowVm
{
    public long Id { get; init; }
    public DateOnly RowDate { get; init; }
    public string Date { get; init; } = "";
    public string OldFreight { get; init; } = "—";
    public string NewFreight { get; init; } = "";
    public string ChangeRs { get; init; } = "—";
    public bool ChangeNegative { get; init; }
    public string ChangePct { get; init; } = "—";
    public string Note { get; init; } = "";

    // Edit form ke liye raw values
    public double MarketVal { get; init; }
    public double RetailVal { get; init; }
    public string RemarksRaw { get; init; } = "";
}

public partial class FreightHistoryViewModel : ViewModelBase
{
    private readonly IFreightAuditReader _reader;
    private readonly ICalculatorEntryWriter _writer;
    private readonly IErrorLogService _errorLog;

    public FreightHistoryViewModel(IFreightAuditReader reader, ICalculatorEntryWriter writer, IErrorLogService errorLog)
    {
        _reader = reader;
        _writer = writer;
        _errorLog = errorLog;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private string _saveStatus = "";

    // ----- Add/Edit form -----
    [ObservableProperty] private bool _isFormOpen;
    [ObservableProperty] private bool _isEditMode;
    [ObservableProperty] private string _formTitle = "Add New Rate";
    [ObservableProperty] private DateTime? _formDate;
    [ObservableProperty] private string _formMarket = "";
    [ObservableProperty] private string _formRetail = "";
    [ObservableProperty] private string _formRemarks = "";
    [ObservableProperty] private string _formError = "";

    private long? _editingId;

    public string FormTotalDisplay
    {
        get
        {
            var m = ParseNum(FormMarket);
            var r = ParseNum(FormRetail);
            return m.HasValue && r.HasValue ? (m.Value + r.Value).ToString("N2", CultureInfo.InvariantCulture) : "—";
        }
    }

    partial void OnFormMarketChanged(string value) => OnPropertyChanged(nameof(FormTotalDisplay));
    partial void OnFormRetailChanged(string value) => OnPropertyChanged(nameof(FormTotalDisplay));

    private static double? ParseNum(string? text) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public ObservableCollection<FreightHistoryRowVm> Rows { get; } = new();

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Loading freight history...";
        try
        {
            var snapshot = await Task.Run(() => _reader.Read());
            Rows.Clear();
            // User directive: NEW freight rates UPAR, old neeche (newest-first)
            foreach (var f in snapshot.Freight.OrderByDescending(f => f.Date))
            {
                var change = f.OldFreight is double o ? (double?)(f.NewFreight - o) : null;
                Rows.Add(new FreightHistoryRowVm
                {
                    Id = f.Id,
                    Date = WtFmt.Iso(f.Date),
                    RowDate = f.Date,
                    OldFreight = f.OldFreight is double old ? WtFmt.Money(old) : "—",
                    NewFreight = WtFmt.Money(f.NewFreight),
                    ChangeRs = change is double c ? WtFmt.Money(c) : "—",
                    ChangeNegative = change is < 0,
                    ChangePct = change is double cc && f.OldFreight is > 0
                        ? WtFmt.Pc(cc / f.OldFreight.Value * 100.0)
                        : "—",
                    Note = f.Note,
                    MarketVal = f.NewMarket ?? 0,
                    RetailVal = f.NewRetail ?? 0,
                    RemarksRaw = f.Note,
                });
            }

            StatusMessage = Rows.Count > 0
                ? "Date-wise actual rate supplied by management, plus anything saved from the Calculator"
                : "No data — import the approved workbook from the Dashboard";
        }
        catch (Exception ex)
        {
            _errorLog.Critical("Freight history load", ex);
            StatusMessage = "Load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----- Add New Rate -----

    [RelayCommand]
    private void OpenAddForm()
    {
        IsEditMode = false;
        FormTitle = "Add New Freight Rate";
        _editingId = null;
        FormDate = DateTime.Today;
        FormMarket = "";
        FormRetail = "";
        FormRemarks = "";
        FormError = "";
        IsFormOpen = true;
    }

    [RelayCommand]
    private void OpenEditForm(FreightHistoryRowVm row)
    {
        IsEditMode = true;
        FormTitle = "Edit Freight Rate — " + WtFmt.Iso(row.RowDate);
        _editingId = row.Id;
        FormDate = row.RowDate.ToDateTime(TimeOnly.MinValue);
        FormMarket = row.MarketVal.ToString("0.##", CultureInfo.InvariantCulture);
        FormRetail = row.RetailVal.ToString("0.##", CultureInfo.InvariantCulture);
        FormRemarks = row.RemarksRaw;
        FormError = "";
        IsFormOpen = true;
    }

    [RelayCommand]
    private void CancelForm() => IsFormOpen = false;

    [RelayCommand]
    private async Task SaveFormAsync()
    {
        FormError = "";
        if (FormDate is null)
        {
            FormError = "Effective date is required.";
            return;
        }

        var market = ParseNum(FormMarket);
        var retail = ParseNum(FormRetail);
        if (market is null || retail is null || market <= 0 || retail <= 0)
        {
            FormError = "Market and Retail must both be valid positive numbers.";
            return;
        }

        IsBusy = true;
        BusyMessage = IsEditMode ? "Updating entry..." : "Adding new rate...";
        try
        {
            var date = DateOnly.FromDateTime(FormDate.Value);
            if (IsEditMode && _editingId is long id)
            {
                await Task.Run(() => _writer.UpdateFreightRate(id, date, market.Value, retail.Value, FormRemarks));
                ShowSaveStatus("Entry updated ✓");
            }
            else
            {
                await Task.Run(() => _writer.AddFreightRate(date, market.Value, retail.Value, FormRemarks));
                ShowSaveStatus("New freight rate added ✓");
            }

            IsFormOpen = false;
            IsBusy = false; // apna busy-guard clear karo warna LoadAsync ka `if (IsBusy) return;` refresh skip kar deta hai (bug: save ke baad list stale rehti thi)
            await LoadAsync();
        }
        catch (InvalidOperationException ex)
        {
            FormError = ex.Message; // friendly duplicate/validation errors form me hi
        }
        catch (Exception ex)
        {
            _errorLog.Error("Freight form save", ex);
            FormError = "Save failed — details in error_log.txt";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----- Delete -----

    [RelayCommand]
    private async Task DeleteRowAsync(FreightHistoryRowVm row)
    {
        // Cross-check popup — Yes/No ke baghair delete nahi hota
        var confirm = System.Windows.MessageBox.Show(
            "Do you really want to DELETE this freight rate?\n\n" +
            "Date: " + WtFmt.Iso(row.RowDate) + "\n" +
            "Market: " + row.NewFreight + " | Retail: Rs " + row.RetailVal.ToString("N2", CultureInfo.InvariantCulture) + "\n\n" +
            "Yes = Delete it  |  No = Do nothing",
            "Delete Confirm - Cross Check",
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
            ShowSaveStatus("Delete failed — details in error_log.txt");
        }
    }

    private async void ShowSaveStatus(string message)
    {
        SaveStatus = message;
        await Task.Delay(3200);
        if (SaveStatus == message) SaveStatus = "";
    }
}

// =====================================================================
// HSD History (web menu 3) — Fuel / Diesel menu ka page
// =====================================================================

public class HsdHistoryRowVm
{
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
    public string OldHsd { get; init; } = "";
    public string CurrentHsd { get; init; } = "";
    public string Difference { get; init; } = "";
    public bool DiffNegative { get; init; }
    public string ChangePct { get; init; } = "";
    public bool PctNegative { get; init; }
    public string DataFlag { get; init; } = "OK";
}

public partial class HsdHistoryViewModel : ViewModelBase
{
    private readonly IFreightAuditReader _reader;
    private readonly ICalculatorEntryWriter _writer;
    private readonly IErrorLogService _errorLog;

    public HsdHistoryViewModel(IFreightAuditReader reader, ICalculatorEntryWriter writer, IErrorLogService errorLog)
    {
        _reader = reader;
        _writer = writer;
        _errorLog = errorLog;
    }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "Working...";
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private string _saveStatus = "";

    [ObservableProperty] private DateTime? _newStartDate;
    [ObservableProperty] private DateTime? _newEndDate;
    [ObservableProperty] private string _newOldHsd = "";
    [ObservableProperty] private string _newCurrentHsd = "";

    public ObservableCollection<HsdHistoryRowVm> Rows { get; } = new();

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage = "Loading HSD history...";
        try
        {
            var snapshot = await Task.Run(() => _reader.Read());
            Rows.Clear();
            foreach (var x in snapshot.Hsd)
            {
                Rows.Add(new HsdHistoryRowVm
                {
                    Start = WtFmt.Iso(x.Start),
                    End = WtFmt.Iso(x.End),
                    OldHsd = WtFmt.Num(x.OldHsd),
                    CurrentHsd = WtFmt.Num(x.NewHsd),
                    Difference = (x.Diff >= 0 ? "+" : "") + WtFmt.Num(x.Diff),
                    DiffNegative = x.Diff < 0,
                    ChangePct = WtFmt.Pc(x.Pct),
                    PctNegative = x.Pct < 0,
                    DataFlag = string.IsNullOrWhiteSpace(x.Flag) ? "OK" : x.Flag,
                });
            }

            StatusMessage = Rows.Count > 0
                ? "Date-wise HSD values — update this daily, independent of any freight change"
                : "No data — import the approved workbook from the Dashboard";
        }
        catch (Exception ex)
        {
            _errorLog.Critical("HSD history load", ex);
            StatusMessage = "Load failed — details error_log.txt me";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Web addDailyHsd — validate → append → fields clear → status.</summary>
    [RelayCommand]
    private async Task AddDailyHsdAsync()
    {
        if (NewStartDate is null || NewEndDate is null
            || !TryParse(NewOldHsd, out var oldHsd) || !TryParse(NewCurrentHsd, out var newHsd))
        {
            System.Windows.MessageBox.Show(
                "Please fill Start date, End date, Old HSD and Current HSD.",
                "BGL Freight Rate Control",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }

        try
        {
            var start = DateOnly.FromDateTime(NewStartDate.Value);
            var end = DateOnly.FromDateTime(NewEndDate.Value);
            await Task.Run(() => _writer.AddManualHsd(start, end, oldHsd, newHsd));
            NewOldHsd = "";
            NewCurrentHsd = "";
            ShowSaveStatus("HSD rate added ✓ — recommendation updated");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _errorLog.Error("HSD manual add", ex);
            ShowSaveStatus("Add failed — details error_log.txt me");
        }
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private async void ShowSaveStatus(string message)
    {
        SaveStatus = message;
        await Task.Delay(3200);
        if (SaveStatus == message) SaveStatus = "";
    }
}
