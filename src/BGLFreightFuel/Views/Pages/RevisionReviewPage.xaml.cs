using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

/// <summary>Freight Recommendation menu — BGL Freight Revision Review Report (workbook sheet jaisa).</summary>
public partial class RevisionReviewPage : UserControl
{
    public RevisionReviewPage(RevisionReviewViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => viewModel.LoadCommand.Execute(null);
    }
}
