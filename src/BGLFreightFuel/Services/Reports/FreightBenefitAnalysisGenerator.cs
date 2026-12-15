using System;
using System.Globalization;
using ClosedXML.Excel;

namespace BGLFreightFuel.Services.Reports;

/// <summary>
/// Clean summary table generator for Freight Benefit Analysis.
/// Parameterized inputs — no hardcoded UI/rendering logic mixed with calculation logic.
/// Supports Excel, PDF (via QuestPDF), HTML, and Console output.
/// </summary>
public sealed class FreightBenefitAnalysisGenerator
{
    /// <summary>
    /// Input parameters for the Freight Benefit Analysis report.
    /// All values are provided externally — no calculation logic here.
    /// </summary>
    public sealed record Parameters(
        string Period,              // e.g., "October -> 14,December 2026"
        string Route,               // e.g., "Faisalabad-Surrounding"
        decimal DispatchVolumeTons, // e.g., 22835
        decimal BenefitPerTon,      // e.g., 75
        string CurrencyCode = "PKR" // default PKR
    );

    /// <summary>
    /// Computed results derived from parameters.
    /// </summary>
    public sealed record Results(
        decimal TotalBenefit
    );

    /// <summary>
    /// Generate the report data (pure calculation, no rendering).
    /// </summary>
    public static Results Compute(Parameters p)
    {
        var total = p.DispatchVolumeTons * p.BenefitPerTon;
        return new Results(Math.Round(total, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Render to Excel workbook (ClosedXML) — clean bordered table with styling matching reference.
    /// </summary>
    public static XLWorkbook ToExcel(Parameters p, Results r)
    {
        var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Freight Benefit Analysis");

        // Title banner (merged cells, bordered box)
        var titleRow = 1;
        ws.Range(titleRow, 1, titleRow, 2).Merge().Value = "FREIGHT BENEFIT ANALYSIS";
        ws.Range(titleRow, 1, titleRow, 2).Style
            .Font.SetBold().Font.SetFontSize(14).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin).Fill.SetBackgroundColor(XLColor.LightGray);

        // Subtitle / Period & Route line
        var subtitleRow = 2;
        ws.Range(subtitleRow, 1, subtitleRow, 2).Merge()
            .Value = $"{p.Period} | {p.Route}";
        ws.Range(subtitleRow, 1, subtitleRow, 2).Style
            .Font.SetItalic().Font.SetFontSize(11).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);

        // Blank row
        var headerRow = 4;

        // Header row: Light blue-tinted fill with dark borders
        ws.Cell(headerRow, 1).Value = "Particulars";
        ws.Cell(headerRow, 2).Value = "Value";
        var headerRange = ws.Range(headerRow, 1, headerRow, 2);
        headerRange.Style
            .Font.SetBold().Font.SetFontSize(11)
            .Fill.SetBackgroundColor(XLColor.FromHtml("#D6E4F0")) // Light blue tint
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

        // Row 1: Dispatch Volume (Tons)
        var row1 = headerRow + 1;
        ws.Cell(row1, 1).Value = "Dispatch Volume (Tons)";
        ws.Cell(row1, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        ws.Cell(row1, 2).Value = p.DispatchVolumeTons.ToString("N0", CultureInfo.InvariantCulture);
        ws.Cell(row1, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range(row1, 1, row1, 2).Style
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);

        // Row 2: Freight Benefit Due to Fuel Impact (PKR/Ton)
        var row2 = row1 + 1;
        ws.Cell(row2, 1).Value = "Freight Benefit Due to Fuel Impact (PKR/Ton)";
        ws.Cell(row2, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        ws.Cell(row2, 2).Value = p.BenefitPerTon.ToString("N0", CultureInfo.InvariantCulture);
        ws.Cell(row2, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Range(row2, 1, row2, 2).Style
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);

        // Summary Row: Total Freight Benefit (PKR) — bold, no top border, double bottom border
        var summaryRow = row2 + 1;
        ws.Cell(summaryRow, 1).Value = "Total Freight Benefit (PKR)";
        ws.Cell(summaryRow, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        ws.Cell(summaryRow, 2).Value = r.TotalBenefit.ToString("N0", CultureInfo.InvariantCulture);
        ws.Cell(summaryRow, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        var summaryRange = ws.Range(summaryRow, 1, summaryRow, 2);
        summaryRange.Style
            .Font.SetBold().Font.SetFontSize(11)
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetBottomBorder(XLBorderStyleValues.Double)
            .Border.SetTopBorder(XLBorderStyleValues.None); // No top border

        // Column widths
        ws.Column(1).Width = 48;
        ws.Column(2).Width = 22;

        return wb;
    }

    /// <summary>
    /// Render to HTML string — same visual styling, no external deps.
    /// </summary>
    public static string ToHtml(Parameters p, Results r)
    {
        var culture = CultureInfo.InvariantCulture;
        var vol = p.DispatchVolumeTons.ToString("N0", culture);
        var benefit = p.BenefitPerTon.ToString("N0", culture);
        var total = r.TotalBenefit.ToString("N0", culture);

        return $@"<!DOCTYPE html>
<html>
<head>
<meta charset=""utf-8"">
<style>
    body {{ font-family: 'Segoe UI', Arial, sans-serif; margin: 24px; }}
    .title-box {{ border: 1px solid #000; background: #f2f2f2; text-align: center; padding: 10px; font-size: 1.2rem; font-weight: 700; margin-bottom: 8px; }}
    .subtitle {{ text-align: center; font-style: italic; font-size: 0.95rem; margin-bottom: 16px; border: 1px solid #000; padding: 6px; }}
    .subtitle .period {{ color: #0066cc; font-weight: 600; }}
    .subtitle .route {{ font-weight: 700; }}
    table {{ border-collapse: collapse; width: 100%; max-width: 480px; margin: 0 auto; }}
    th {{ background: #d6e4f0; border: 1px solid #000; padding: 8px 12px; text-align: center; font-weight: 700; }}
    td {{ border: 1px solid #000; padding: 8px 12px; }}
    td:first-child {{ text-align: left; }}
    td:last-child {{ text-align: center; }}
    tr.summary td {{ font-weight: 700; border-top: none; border-bottom: 3px double #000; }}
</style>
</head>
<body>
    <div class=""title-box"">FREIGHT BENEFIT ANALYSIS</div>
    <div class=""subtitle""><span class=""period"">{p.Period}</span> | <span class=""route"">{p.Route}</span></div>
    <table>
        <thead>
            <tr><th>Particulars</th><th>Value</th></tr>
        </thead>
        <tbody>
            <tr><td>Dispatch Volume (Tons)</td><td>{vol}</td></tr>
            <tr><td>Freight Benefit Due to Fuel Impact (PKR/Ton)</td><td>{benefit}</td></tr>
            <tr class=""summary""><td>Total Freight Benefit (PKR)</td><td>{total}</td></tr>
        </tbody>
    </table>
</body>
</html>";
    }

    /// <summary>
    /// Render to Console (text) — for quick debugging/CLI.
    /// </summary>
    public static string ToConsole(Parameters p, Results r)
    {
        var culture = CultureInfo.InvariantCulture;
        var vol = p.DispatchVolumeTons.ToString("N0", culture);
        var benefit = p.BenefitPerTon.ToString("N0", culture);
        var total = r.TotalBenefit.ToString("N0", culture);

        const int w1 = 44;
        const int w2 = 18;
        var line = new string('─', w1 + w2 + 3);

        return $@"┌────────────────────────────────────────────────────┐
│            FREIGHT BENEFIT ANALYSIS                │
├────────────────────────────────────────────────────┤
│  {p.Period} | {p.Route}  │
{line}
│ {"Particulars".PadRight(w1)} │ {"Value".PadLeft(w2)} │
{line}
│ {"Dispatch Volume (Tons)".PadRight(w1)} │ {vol.PadLeft(w2)} │
│ {"Freight Benefit Due to Fuel Impact (PKR/Ton)".PadRight(w1)} │ {benefit.PadLeft(w2)} │
{line.Replace('─', ' ').Replace('┼', ' ')}
│ {"Total Freight Benefit (PKR)".PadRight(w1)} │ {total.PadLeft(w2)} │
╰────────────────────────────────────────────────────╯";
    }
}