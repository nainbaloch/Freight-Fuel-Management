using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class CalculatorPage : UserControl
{
    public CalculatorPage(CalculatorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.PageLoadedCommand.Execute(null);
    }
}
