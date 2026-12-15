using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class DailyImpactPage : UserControl
{
    private readonly DailyImpactViewModel _viewModel;
    private bool _hasLoaded = false;

    public DailyImpactPage(DailyImpactViewModel viewModel)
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
}
