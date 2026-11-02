using System.Windows;
using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class DashboardPage : UserControl
{
    private bool _loaded;

    public DashboardPage(DashboardViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void DashboardPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        if (DataContext is DashboardViewModel vm)
        {
            vm.LoadCommand.Execute(null);
        }
    }
}
