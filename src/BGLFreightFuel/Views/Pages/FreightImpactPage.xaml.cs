using System.Windows;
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
                // Page pane ki width par fit karo — dayein khali patti na dikhe.
                Dispatcher.InvokeAsync(FitZoom, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        };

        Viewer.SizeChanged += (_, _) => FitZoom();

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

    private void FitZoom()
    {
        if (Viewer.Document is not { PageWidth: > 0 } doc || Viewer.ActualWidth < 60)
        {
            return;
        }
        if (DataContext is not FreightImpactViewModel vm)
        {
            return;
        }
        var avail = Viewer.ActualWidth - SystemParameters.VerticalScrollBarWidth - 12;
        vm.ZoomPercent = Math.Clamp(avail / doc.PageWidth * 100.0, 30, 200);
    }
}
