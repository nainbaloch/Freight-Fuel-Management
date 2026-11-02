using System.Windows;
using System.Windows.Controls;
using BGLFreightFuel.Services.Navigation;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views;

public partial class MainWindow : Window
{
    private readonly Func<string, UserControl> _pageFactory;
    private readonly MainWindowViewModel _viewModel;
    private readonly Services.ErrorLog.IErrorLogService? _errorLog;
    private string? _currentPageName;

    public MainWindow(MainWindowViewModel viewModel, Func<string, UserControl> pageFactory, INavigationService? navigation = null, Services.ErrorLog.IErrorLogService? errorLog = null)
    {
        _errorLog = errorLog;
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _pageFactory = pageFactory;

        viewModel.SelectedMenuItem ??= viewModel.MenuItems[0];
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedMenuItem))
            {
                ShowPage(viewModel.SelectedMenuItem);
            }
        };
        ShowPage(viewModel.SelectedMenuItem);

        // Date wise Impact ka Edit Calculator menu kholta hai (web applyDraft navigation ka barabar).
        if (navigation is not null)
        {
            navigation.MenuRequested += name =>
            {
                Dispatcher.Invoke(() =>
                {
                    var target = viewModel.MenuItems.FirstOrDefault(m => m.Name == name);
                    if (target is not null) viewModel.SelectedMenuItem = target;
                });
            };
        }
    }

    private void ShowPage(ViewModels.MenuItemViewModel? item)
    {
        if (item is null || _currentPageName == item.Name) return;
        try
        {
            var page = _pageFactory(item.Name);
            ContentHost.Content = page;
            _currentPageName = item.Name; // sirf success par set — fail par agli click dobara koshish kare
        }
        catch (Exception ex)
        {
            _currentPageName = null;
            _errorLog?.Critical("Page navigation", ex);
            MessageBox.Show(
                "Menu load nahi hua: " + ex.Message + "\n\nDetails error_log.txt me hain.",
                "BGL Freight & Fuel Monitoring System",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
