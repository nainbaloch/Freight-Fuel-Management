using System.Windows.Controls;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

/// <summary>
/// Freight Impact menu — Excel import, PDF jaisa preview, Print / Save as PDF.
/// FlowDocumentScrollViewer.Document dependency property nahi hai, isliye preview document yahan code-behind se set hota hai.
/// </summary>
public partial class FreightImpactPage : UserControl
{
    public FreightImpactPage(FreightImpactViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FreightImpactViewModel.PreviewDocument))
            {
                Viewer.Document = viewModel.PreviewDocument;
            }
        };

        // Menu khulte hi manual entries + month dropdown load (bina Excel ke bhi report).
        Loaded += async (_, _) =>
        {
            try
            {
                await viewModel.InitializeAsync();
            }
            catch
            {
                // InitializeAsync khud errors log karta hai; navigation kabhi block na ho.
            }
        };
    }
}
