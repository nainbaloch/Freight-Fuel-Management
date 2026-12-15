using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class DateWiseImpactPage : UserControl
{
    private readonly DateWiseImpactViewModel _viewModel;
    private bool _hasLoaded = false;

    public DateWiseImpactPage(DateWiseImpactViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (!_hasLoaded)
        {
            _hasLoaded = true;
            _viewModel.LoadCommand.Execute(null);
        }
    }

    // Web: filters sirf display badalte hain — input par turant re-render.
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => _viewModel.FiltersChangedCommand.Execute(null);

    private void Impact_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Tab)
        {
            _viewModel.ImpactChangedCommand.Execute(null);
        }
    }
}
