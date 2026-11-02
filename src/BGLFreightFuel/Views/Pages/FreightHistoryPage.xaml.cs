using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class FreightHistoryPage : UserControl
{
    public FreightHistoryPage(FreightHistoryViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.LoadCommand.Execute(null);
    }
}
