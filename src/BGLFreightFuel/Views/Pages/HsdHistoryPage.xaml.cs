using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class HsdHistoryPage : UserControl
{
    public HsdHistoryPage(HsdHistoryViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.LoadCommand.Execute(null);
    }
}
