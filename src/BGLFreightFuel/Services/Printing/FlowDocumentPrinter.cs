using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace BGLFreightFuel.Services.Printing;

/// <summary>
/// FlowDocument ko Windows print dialog se print karta hai, ya "Microsoft Print to PDF" printer se PDF banata hai
/// (Windows khud Save As window kholta hai). Koi extra library nahi chahiye.
/// </summary>
internal static class FlowDocumentPrinter
{
    private const string PdfPrinterHint = "Print to PDF";

    /// <returns>true agar job bhej di gayi; false agar user ne cancel kiya ya PDF printer nahi mila.</returns>
    public static bool Print(FlowDocument document, string jobTitle, bool saveAsPdf, FreightImpactPageSize pageSize)
    {
        var dialog = new PrintDialog();

        if (saveAsPdf)
        {
            var pdfQueue = FindPdfQueue();
            if (pdfQueue is null)
            {
                MessageBox.Show(
                    "\"Microsoft Print to PDF\" printer is computer par nahi mila.\n\n" +
                    "Print button dabayein aur apna koi PDF printer chunein.",
                    "BGL Freight & Fuel Monitoring System",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            dialog.PrintQueue = pdfQueue;
        }
        else if (dialog.ShowDialog() != true)
        {
            return false;
        }

        // Report landscape hai — printer default portrait ho to bhi kagaz sahi rahe.
        dialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
        dialog.PrintTicket.PageMediaSize = new PageMediaSize(
            pageSize == FreightImpactPageSize.A3Landscape ? PageMediaSizeName.ISOA3 : PageMediaSizeName.ISOA4);

        var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
        dialog.PrintDocument(paginator, jobTitle);
        return true;
    }

    private static PrintQueue? FindPdfQueue()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueues()
                .FirstOrDefault(q => q.Name.Contains(PdfPrinterHint, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }
}
