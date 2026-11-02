using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using BGLFreightFuel.Services.Printing;
using BGLFreightFuel.ViewModels;

namespace BGLFreightFuel.Views.Pages;

public partial class FreightImpactPage : UserControl
{
    private readonly FreightImpactViewModel _viewModel;
    public FreightImpactPage(FreightImpactViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.GetReport() is null)
        {
            MessageBox.Show("Please import an Excel workbook first.", "Freight Impact",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true) return;
            var document = _viewModel.BuildPrintDocument();
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            document.PagePadding = new Thickness(22);
            IDocumentPaginatorSource paginator = document;
            dialog.PrintDocument(paginator.DocumentPaginator, "BGL Freight Impact Report");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Print failed: {ex.Message}", "Freight Impact",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
