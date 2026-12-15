using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

/// <summary>
/// Daily Impact menu — Tab 1: Excel Daily Impact sheet replica + Print (approved Daywise PDF).
/// Tab 2: approved web tool ka Date wise Impact audit (nested page).
/// </summary>
public partial class DailyImpactSheetPage : UserControl
{
    private readonly DailyImpactExcelViewModel _excelViewModel;
    private bool _hasLoaded = false;

    public DailyImpactSheetPage(DailyImpactExcelViewModel excelViewModel, DateWiseImpactPage auditPage)
    {
        InitializeComponent();
        _excelViewModel = excelViewModel;
        TabDaily.DataContext = excelViewModel;
        AuditHost.Content = auditPage;
        
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!_hasLoaded)
        {
            _hasLoaded = true;
            _excelViewModel.LoadCommand.Execute(null);
        }
        // Also refresh when tab becomes visible again
        TabControl tabControl = FindParent<TabControl>(this);
        if (tabControl != null)
        {
            tabControl.SelectionChanged += (_, _) => 
            {
                if (tabControl.SelectedItem == TabDaily)
                {
                    _excelViewModel.LoadCommand.Execute(null);
                }
            };
        }
    }

    private static T FindParent<T>(System.Windows.DependencyObject child) where T : System.Windows.DependencyObject
    {
        var parent = System.Windows.Media.VisualTreeHelper.GetParent(child);
        while (parent != null && parent is not T)
        {
            parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
        }
        return parent as T;
    }
}
