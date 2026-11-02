using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

/// <summary>
/// Daily Impact menu — Tab 1: Excel Daily Impact sheet replica + Print (approved Daywise PDF).
/// Tab 2: approved web tool ka Date wise Impact audit (nested page).
/// </summary>
public partial class DailyImpactSheetPage : UserControl
{
    public DailyImpactSheetPage(DailyImpactExcelViewModel excelViewModel, DateWiseImpactPage auditPage)
    {
        InitializeComponent();
        TabDaily.DataContext = excelViewModel;
        AuditHost.Content = auditPage;
        Loaded += (_, _) => excelViewModel.LoadCommand.Execute(null);
    }
}
