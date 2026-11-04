using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BGLFreightFuel.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    public string AppTitle { get; } = "BGL Freight & Fuel Monitoring System";

    public string Publisher { get; } = "Bridgeline Global Logistics Pvt Ltd";

    public string AppVersion { get; } =
        "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0");

    /// <summary>Approved 10-menu mapping (user-confirmed 2026-10-29).</summary>
    public ObservableCollection<MenuItemViewModel> MenuItems { get; } = new()
    {
        new() { Name = "Dashboard",     Icon = "\U0001F4CA", Description = "Overall summary, current freight, HSD rate and key indicators" },
        new() { Name = "Calculator",    Icon = "\U0001F9EE", Description = "HSD change ke mutabiq expected freight calculation" },
        new() { Name = "Freight Rates", Icon = "\U0001F69B", Description = "Market, Retail and Total freight rates and history" },
        new() { Name = "Fuel / Diesel", Icon = "\u26FD",     Description = "HSD rates, old/new diesel prices and effective-date history" },
        new() { Name = "Freight Recommendation",  Icon = "\U0001F4C5", Description = "Freight Revision Review Report — workbook-aligned view" },
        new() { Name = "Daily Impact",     Icon = "📅", Description = "Diesel rate daily impact sheet and audit" },
        new() { Name = "Freight Impact",    Icon = "📑", Description = "October Daywise report — Excel import, actual vs expected freight, print" },
        new() { Name = "Reports",       Icon = "\U0001F4C4", Description = "Corporate summary, PDF generate/print/export" },
        new() { Name = "Email",         Icon = "\u2709\uFE0F", Description = "Prepare and send reports in the report email format" },
        new() { Name = "Automation",    Icon = "\u23F1\uFE0F", Description = "PSO HSD rate check and scheduled automation" },
        new() { Name = "Settings",      Icon = "\u2699\uFE0F", Description = "Calculation baselines aur application settings" },
        new() { Name = "Backup",        Icon = "\U0001F4BE", Description = "Application data backup and restore" },
    };

    [ObservableProperty]
    private MenuItemViewModel? _selectedMenuItem;

    [ObservableProperty]
    private string _statusText = "Ready — Step 1 foundation (MVVM + DI + error logging) complete";

    partial void OnSelectedMenuItemChanged(MenuItemViewModel? value)
    {
        StatusText = value is null
            ? "Ready"
            : $"{value.Name} — {value.Description}";
    }
}
