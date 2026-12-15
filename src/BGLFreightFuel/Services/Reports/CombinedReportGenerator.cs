using System;
using System.Globalization;
using ClosedXML.Excel;

namespace BGLFreightFuel.Services.Reports;

/// <summary>
/// Combined report generator: merges "GREY CEMENT | DIESEL & FREIGHT RATE" 
/// and "FREIGHT BENEFIT ANALYSIS" into a single Excel/HTML/Console output.
/// </summary>
public sealed class CombinedReportGenerator
{
    // ──────────────────────────────────────────────────────────────────────
    // 1. GREY CEMENT | DIESEL & FREIGHT RATE TABLE
    // ──────────────────────────────────────────────────────────────────────

    public sealed record DieselFreightParameters(
        string Period,                    // e.g., "October -> 14,December 2026"
        string Route,                     // e.g., "Faisalabad-Surrounding"
        // Diesel rates
        decimal DieselRateStart,          // e.g., 243.84
        decimal DieselRateEnd,            // e.g., 251.77
        decimal DieselChange,             // e.g., 7.93
        decimal DieselChangePct,          // e.g., 3.25
        // Freight rates (Market)
        decimal MarketFreightStart,       // e.g., 2969
        decimal MarketFreightEnd,         // e.g., 3044
        decimal MarketFreightChange,      // e.g., 75
        decimal MarketFreightChangePct,   // e.g., 2.53
        // Freight rates (Retail)
        decimal RetailFreightStart,       // e.g., 3544
        decimal RetailFreightEnd,         // e.g., 3625
        decimal RetailFreightChange,      // e.g., 81
        decimal RetailFreightChangePct,   // e.g., 2.29
        // Optional with defaults (must come last)
        string CementType = "GREY CEMENT",
        string CurrencyCode = "PKR"
    );

    // ──────────────────────────────────────────────────────────────────────
    // 2. FREIGHT BENEFIT ANALYSIS TABLE
    // ──────────────────────────────────────────────────────────────────────

    public sealed record FreightBenefitParameters(
        string Period,
        string Route,
        decimal DispatchVolumeTons,
        decimal BenefitPerTon,
        string CurrencyCode = "PKR"
    );

    public sealed record FreightBenefitResults(
        decimal TotalBenefit
    );

    public static FreightBenefitResults ComputeBenefit(FreightBenefitParameters p)
        => new(Math.Round(p.DispatchVolumeTons * p.BenefitPerTon, 0, MidpointRounding.AwayFromZero));

    // ──────────────────────────────────────────────────────────────────────
    // EXCEL OUTPUT — Combined workbook with two sheets
    // ──────────────────────────────────────────────────────────────────────

    public static XLWorkbook ToExcel(
        DieselFreightParameters dieselParams,
        FreightBenefitParameters benefitParams,
        FreightBenefitResults benefitResults)
    {
        var wb = new XLWorkbook();

        // Sheet 1: Diesel & Freight Rate
        var ws1 = wb.Worksheets.Add("Diesel & Freight Rate");
        BuildDieselFreightSheet(ws1, dieselParams);

        // Sheet 2: Freight Benefit Analysis
        var ws2 = wb.Worksheets.Add("Freight Benefit Analysis");
        BuildBenefitSheet(ws2, benefitParams, benefitResults);

        return wb;
    }

    private static void BuildDieselFreightSheet(IXLWorksheet ws, DieselFreightParameters p)
    {
        var culture = CultureInfo.InvariantCulture;
        int row = 1;

        // Title banner
        ws.Range(row, 1, row, 4).Merge().Value = $"{p.CementType} | DIESEL & FREIGHT RATE";
        ws.Range(row, 1, row, 4).Style
            .Font.SetBold().Font.SetFontSize(14).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin).Fill.SetBackgroundColor(XLColor.LightGray);
        row++;

        // Subtitle
        ws.Range(row, 1, row, 4).Merge().Value = $"{p.Period} | {p.Route}";
        ws.Range(row, 1, row, 4).Style
            .Font.SetItalic().Font.SetFontSize(11).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        row += 2;

        // Header row
        ws.Cell(row, 1).Value = "Particulars";
        ws.Cell(row, 2).Value = "Start";
        ws.Cell(row, 3).Value = "End";
        ws.Cell(row, 4).Value = "Change (%)";
        var hdr = ws.Range(row, 1, row, 4);
        hdr.Style
            .Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#D6E4F0"))
            .Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        row++;

        // Diesel section header
        ws.Range(row, 1, row, 4).Merge().Value = "DIESEL (HSD) RATE";
        ws.Range(row, 1, row, 4).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2EFDA"));
        row++;

        // Diesel row
        ws.Cell(row, 1).Value = "HSD Rate (PKR/Ltr)";
        ws.Cell(row, 2).Value = p.DieselRateStart.ToString("N2", culture);
        ws.Cell(row, 3).Value = p.DieselRateEnd.ToString("N2", culture);
        ws.Cell(row, 4).Value = $"{p.DieselChange.ToString("N2", culture)} ({p.DieselChangePct.ToString("N2", culture)}%)";
        StyleDataRow(ws.Range(row, 1, row, 4));
        row++;

        // Freight section header
        ws.Range(row, 1, row, 4).Merge().Value = "FREIGHT RATE (MARKET)";
        ws.Range(row, 1, row, 4).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2EFDA"));
        row++;

        // Market freight row
        ws.Cell(row, 1).Value = "Market Freight (PKR/Ton)";
        ws.Cell(row, 2).Value = p.MarketFreightStart.ToString("N0", culture);
        ws.Cell(row, 3).Value = p.MarketFreightEnd.ToString("N0", culture);
        ws.Cell(row, 4).Value = $"{p.MarketFreightChange.ToString("N0", culture)} ({p.MarketFreightChangePct.ToString("N2", culture)}%)";
        StyleDataRow(ws.Range(row, 1, row, 4));
        row++;

        // Freight section header - Retail
        ws.Range(row, 1, row, 4).Merge().Value = "FREIGHT RATE (RETAIL DELIVERY)";
        ws.Range(row, 1, row, 4).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2EFDA"));
        row++;

        // Retail freight row
        ws.Cell(row, 1).Value = "Retail Freight (PKR/Ton)";
        ws.Cell(row, 2).Value = p.RetailFreightStart.ToString("N0", culture);
        ws.Cell(row, 3).Value = p.RetailFreightEnd.ToString("N0", culture);
        ws.Cell(row, 4).Value = $"{p.RetailFreightChange.ToString("N0", culture)} ({p.RetailFreightChangePct.ToString("N2", culture)}%)";
        StyleDataRow(ws.Range(row, 1, row, 4));

        // Column widths
        ws.Column(1).Width = 32;
        ws.Column(2).Width = 16;
        ws.Column(3).Width = 16;
        ws.Column(4).Width = 22;
    }

    private static void BuildBenefitSheet(IXLWorksheet ws, FreightBenefitParameters p, FreightBenefitResults r)
    {
        var culture = CultureInfo.InvariantCulture;
        int row = 1;

        // Title banner
        ws.Range(row, 1, row, 2).Merge().Value = "FREIGHT BENEFIT ANALYSIS";
        ws.Range(row, 1, row, 2).Style
            .Font.SetBold().Font.SetFontSize(14).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin).Fill.SetBackgroundColor(XLColor.LightGray);
        row++;

        // Subtitle
        ws.Range(row, 1, row, 2).Merge().Value = $"{p.Period} | {p.Route}";
        ws.Range(row, 1, row, 2).Style
            .Font.SetItalic().Font.SetFontSize(11).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        row += 2;

        // Header
        ws.Cell(row, 1).Value = "Particulars";
        ws.Cell(row, 2).Value = "Value";
        var hdr = ws.Range(row, 1, row, 2);
        hdr.Style
            .Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#D6E4F0"))
            .Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        row++;

        // Row 1
        ws.Cell(row, 1).Value = "Dispatch Volume (Tons)";
        ws.Cell(row, 2).Value = p.DispatchVolumeTons.ToString("N0", culture);
        StyleDataRow(ws.Range(row, 1, row, 2), leftAlign: true);
        row++;

        // Row 2
        ws.Cell(row, 1).Value = "Freight Benefit Due to Fuel Impact (PKR/Ton)";
        ws.Cell(row, 2).Value = p.BenefitPerTon.ToString("N0", culture);
        StyleDataRow(ws.Range(row, 1, row, 2), leftAlign: true);
        row++;

        // Summary row - bold, no top border, double bottom border
        ws.Cell(row, 1).Value = "Total Freight Benefit (PKR)";
        ws.Cell(row, 1).Value = "Total Freight Benefit (PKR)";
        ws.Cell(row, 1).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
        ws.Cell(row, 2).Value = r.TotalBenefit.ToString("N0", culture);
        ws.Cell(row, 2).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        var sumRange = ws.Range(row, 1, row, 2);
        sumRange.Style
            .Font.SetBold()
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetTopBorder(XLBorderStyleValues.None)
            .Border.SetBottomBorder(XLBorderStyleValues.Double);

        ws.Column(1).Width = 48;
        ws.Column(2).Width = 22;
    }

    private static void StyleDataRow(IXLRange range, bool leftAlign = false)
    {
        range.Style
            .Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        if (leftAlign)
        {
            range.FirstCell().Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);
            range.LastCell().Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        }
        else
        {
            range.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    // HTML OUTPUT — Combined single page
    // ──────────────────────────────────────────────────────────────────────

    public static string ToHtml(
        DieselFreightParameters dieselParams,
        FreightBenefitParameters benefitParams,
        FreightBenefitResults benefitResults)
    {
        var culture = CultureInfo.InvariantCulture;

        var dieselHtml = BuildDieselFreightHtml(dieselParams, culture);
        var benefitHtml = BuildBenefitHtml(benefitParams, benefitResults, culture);

        return $@"<!DOCTYPE html>
<html>
<head>
<meta charset=""utf-8"">
<style>
    body {{ font-family: 'Segoe UI', Arial, sans-serif; margin: 24px; line-height: 1.4; }}
    .section {{ margin-bottom: 32px; }}
    .title-box {{ border: 1px solid #000; background: #f2f2f2; text-align: center; padding: 10px; font-size: 1.2rem; font-weight: 700; margin-bottom: 8px; }}
    .subtitle {{ text-align: center; font-style: italic; font-size: 0.95rem; margin-bottom: 16px; border: 1px solid #000; padding: 6px; }}
    .subtitle .period {{ color: #0066cc; font-weight: 600; }}
    .subtitle .route {{ font-weight: 700; }}
    table {{ border-collapse: collapse; width: 100%; max-width: 720px; margin: 0 auto 16px; }}
    th {{ background: #d6e4f0; border: 1px solid #000; padding: 8px 12px; text-align: center; font-weight: 700; }}
    td {{ border: 1px solid #000; padding: 8px 12px; }}
    td:first-child {{ text-align: left; }}
    td:not(:first-child) {{ text-align: center; }}
    .section-header {{ background: #e2efda; font-weight: 700; text-align: left; }}
    tr.summary td {{ font-weight: 700; border-top: none; border-bottom: 3px double #000; }}
</style>
</head>
<body>
    {dieselHtml}
    {benefitHtml}
</body>
</html>";
    }

    private static string BuildDieselFreightHtml(DieselFreightParameters p, CultureInfo culture)
    {
        return $@"
    <div class=""section"">
        <div class=""title-box"">{p.CementType} | DIESEL & FREIGHT RATE</div>
        <div class=""subtitle""><span class=""period"">{p.Period}</span> | <span class=""route"">{p.Route}</span></div>
        <table>
            <thead>
                <tr><th>Particulars</th><th>Start</th><th>End</th><th>Change (%)</th></tr>
            </thead>
            <tbody>
                <tr class=""section-header""><td colspan=""4"">DIESEL (HSD) RATE</td></tr>
                <tr>
                    <td>HSD Rate (PKR/Ltr)</td>
                    <td>{p.DieselRateStart.ToString("N2", culture)}</td>
                    <td>{p.DieselRateEnd.ToString("N2", culture)}</td>
                    <td>{p.DieselChange.ToString("N2", culture)} ({p.DieselChangePct.ToString("N2", culture)}%)</td>
                </tr>
                <tr class=""section-header""><td colspan=""4"">FREIGHT RATE (MARKET)</td></tr>
                <tr>
                    <td>Market Freight (PKR/Ton)</td>
                    <td>{p.MarketFreightStart.ToString("N0", culture)}</td>
                    <td>{p.MarketFreightEnd.ToString("N0", culture)}</td>
                    <td>{p.MarketFreightChange.ToString("N0", culture)} ({p.MarketFreightChangePct.ToString("N2", culture)}%)</td>
                </tr>
                <tr class=""section-header""><td colspan=""4"">FREIGHT RATE (RETAIL DELIVERY)</td></tr>
                <tr>
                    <td>Retail Freight (PKR/Ton)</td>
                    <td>{p.RetailFreightStart.ToString("N0", culture)}</td>
                    <td>{p.RetailFreightEnd.ToString("N0", culture)}</td>
                    <td>{p.RetailFreightChange.ToString("N0", culture)} ({p.RetailFreightChangePct.ToString("N2", culture)}%)</td>
                </tr>
            </tbody>
        </table>
    </div>";
    }

    private static string BuildBenefitHtml(FreightBenefitParameters p, FreightBenefitResults r, CultureInfo culture)
    {
        var vol = p.DispatchVolumeTons.ToString("N0", culture);
        var benefit = p.BenefitPerTon.ToString("N0", culture);
        var total = r.TotalBenefit.ToString("N0", culture);

        return $@"
    <div class=""section"">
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
    </div>";
    }

    // ──────────────────────────────────────────────────────────────────────
    // CONSOLE OUTPUT — Combined
    // ──────────────────────────────────────────────────────────────────────

    public static string ToConsole(
        DieselFreightParameters dieselParams,
        FreightBenefitParameters benefitParams,
        FreightBenefitResults benefitResults)
    {
        var culture = CultureInfo.InvariantCulture;
        var diesel = BuildDieselFreightConsole(dieselParams, culture);
        var benefit = BuildBenefitConsole(benefitParams, benefitResults, culture);
        return diesel + "\n\n" + benefit;
    }

    private static string BuildDieselFreightConsole(DieselFreightParameters p, CultureInfo culture)
    {
        const int w1 = 30, w2 = 14, w3 = 14, w4 = 22;
        var line = new string('─', w1 + w2 + w3 + w4 + 5);
        var ds = p.DieselRateStart.ToString("N2", culture);
        var de = p.DieselRateEnd.ToString("N2", culture);
        var dc = $"{p.DieselChange.ToString("N2", culture)} ({p.DieselChangePct.ToString("N2", culture)}%)";
        var ms = p.MarketFreightStart.ToString("N0", culture);
        var me = p.MarketFreightEnd.ToString("N0", culture);
        var mc = $"{p.MarketFreightChange.ToString("N0", culture)} ({p.MarketFreightChangePct.ToString("N2", culture)}%)";
        var rs = p.RetailFreightStart.ToString("N0", culture);
        var re = p.RetailFreightEnd.ToString("N0", culture);
        var rc = $"{p.RetailFreightChange.ToString("N0", culture)} ({p.RetailFreightChangePct.ToString("N2", culture)}%)";

        return $@"┌────────────────────────────────────────────────────────────────────┐
│         {p.CementType} | DIESEL & FREIGHT RATE                 │
├────────────────────────────────────────────────────────────────────┤
│  {p.Period} | {p.Route}                                      │
{line}
│ {"Particulars".PadRight(w1)} │ {"Start".PadLeft(w2)} │ {"End".PadLeft(w3)} │ {"Change (%)".PadLeft(w4)} │
{line}
│ {"DIESEL (HSD) RATE".PadRight(w1 + w2 + w3 + w4 + 3)} │
│ {"HSD Rate (PKR/Ltr)".PadRight(w1)} │ {ds.PadLeft(w2)} │ {de.PadLeft(w3)} │ {dc.PadLeft(w4)} │
│ {"FREIGHT RATE (MARKET)".PadRight(w1 + w2 + w3 + w4 + 3)} │
│ {"Market Freight (PKR/Ton)".PadRight(w1)} │ {ms.PadLeft(w2)} │ {me.PadLeft(w3)} │ {mc.PadLeft(w4)} │
│ {"FREIGHT RATE (RETAIL)".PadRight(w1 + w2 + w3 + w4 + 3)} │
│ {"Retail Freight (PKR/Ton)".PadRight(w1)} │ {rs.PadLeft(w2)} │ {re.PadLeft(w3)} │ {rc.PadLeft(w4)} │
{line}";
    }

    private static string BuildBenefitConsole(FreightBenefitParameters p, FreightBenefitResults r, CultureInfo culture)
    {
        const int w1 = 44, w2 = 18;
        var line = new string('─', w1 + w2 + 3);
        var vol = p.DispatchVolumeTons.ToString("N0", culture);
        var benefit = p.BenefitPerTon.ToString("N0", culture);
        var total = r.TotalBenefit.ToString("N0", culture);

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