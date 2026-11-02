using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using BGLFreightFuel.Services.Database;
using ClosedXML.Excel;

namespace BGLFreightFuel.Services.Printing;

public sealed class FreightImpactDailyRow
{
    public DateOnly Date { get; init; }
    public int Trips { get; init; }
    public decimal Tonnage { get; init; }
    public decimal? DieselRate { get; init; }
    public decimal CombinedRate { get; init; }
    public decimal MarketActual { get; init; }
    public decimal MarketExpectedRate { get; init; }
    public decimal MarketExpected { get; init; }
    public decimal MarketDifference => MarketExpected - MarketActual;
    public decimal RetailActual { get; init; }
    public decimal RetailExpectedRate { get; init; }
    public decimal RetailExpected { get; init; }
    public decimal RetailDifference => RetailExpected - RetailActual;
    public decimal CombinedActual { get; init; }
    public decimal CombinedExpectedRate => MarketExpectedRate + RetailExpectedRate;
    public decimal CombinedExpected => MarketExpected + RetailExpected;
    public decimal CombinedDifference => CombinedExpected - CombinedActual;
}

public sealed class FreightImpactReport
{
    public string SourceFile { get; init; } = "";
    public DateOnly FromDate { get; init; }
    public DateOnly ToDate { get; init; }
    public decimal CombinedRate { get; init; }
    public IReadOnlyList<FreightImpactDailyRow> Rows { get; init; } = Array.Empty<FreightImpactDailyRow>();
    public int Trips => Rows.Sum(r => r.Trips);
    public decimal Tonnage => Rows.Sum(r => r.Tonnage);
    public decimal MarketActual => Rows.Sum(r => r.MarketActual);
    public decimal MarketExpected => Rows.Sum(r => r.MarketExpected);
    public decimal RetailActual => Rows.Sum(r => r.RetailActual);
    public decimal RetailExpected => Rows.Sum(r => r.RetailExpected);
    public decimal CombinedActual => Rows.Sum(r => r.CombinedActual);
    public decimal CombinedExpected => Rows.Sum(r => r.CombinedExpected);
    public decimal MarketDifference => MarketExpected - MarketActual;
    public decimal RetailDifference => RetailExpected - RetailActual;
    public decimal CombinedDifference => CombinedExpected - CombinedActual;
    public int MissingDieselDays => Rows.Count(r => r.DieselRate is null);
}

public interface IFreightImpactService
{
    FreightImpactReport Import(string workbookPath);
    FlowDocument BuildDocument(FreightImpactReport report);
}

/// <summary>
/// Read-only importer and A4 landscape print renderer for the approved B-line master:
/// Truck #, Qty, TLA DateTime, Freight. A trip is one unique truck/date pair; zero-Qty
/// groups remain trips to match the workbook audit. No source workbook is ever saved.
/// </summary>
public sealed class FreightImpactService : IFreightImpactService
{
    private const decimal MarketActualRate = 3128m;
    private const decimal MarketBaseRate = 3128m;
    private const decimal MarketBaseDiesel = 403.32m;
    private const decimal RetailBaseRate = 500m;
    private const decimal RetailActualRateFallback = 575m;
    private const decimal RetailBaseDiesel = 255.14m;
    private const decimal ImpactFactor = 0.5m;

    private static readonly Color Navy = Color.FromRgb(19, 57, 83);
    private static readonly Color Teal = Color.FromRgb(8, 117, 170);
    private static readonly Color LightBlue = Color.FromRgb(232, 243, 250);
    private static readonly Color Border = Color.FromRgb(185, 211, 227);
    private static readonly Color Red = Color.FromRgb(192, 0, 0);
    private static readonly Color RedFill = Color.FromRgb(253, 238, 238);
    private static readonly Color Green = Color.FromRgb(0, 128, 75);
    private static readonly Color GreenFill = Color.FromRgb(232, 247, 239);

    private readonly IFreightAuditReader _auditReader;

    public FreightImpactService(IFreightAuditReader auditReader) => _auditReader = auditReader;

    public FreightImpactReport Import(string workbookPath)
    {
        if (!File.Exists(workbookPath)) throw new FileNotFoundException("Selected Excel file was not found.", workbookPath);

        using var workbook = new XLWorkbook(workbookPath);
        var sheet = workbook.Worksheets.FirstOrDefault(w =>
            string.Equals(w.Name.Trim(), "bLine", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(w.Name.Trim(), "B-Line", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Workbook mein 'bLine' sheet nahi mili. Required columns: Truck #, Qty, TLA DateTime, Freight.");

        var headerRow = FindHeaderRow(sheet);
        var columns = FindColumns(sheet, headerRow);
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? headerRow;
        var sourceRows = new List<SourceRow>();
        var issues = new List<string>();

        for (var row = headerRow + 1; row <= lastRow; row++)
        {
            var truck = sheet.Cell(row, columns.Truck).GetString().Trim();
            var qtyCell = sheet.Cell(row, columns.Qty);
            var dateCell = sheet.Cell(row, columns.Date);
            var freightCell = sheet.Cell(row, columns.Freight);
            if (string.IsNullOrWhiteSpace(truck) && qtyCell.IsEmpty() && dateCell.IsEmpty() && freightCell.IsEmpty())
                continue;

            if (string.IsNullOrWhiteSpace(truck))
            {
                issues.Add($"Row {row}: Truck # is blank.");
                continue;
            }
            if (!TryDecimal(qtyCell, out var qty) || qty < 0)
            {
                issues.Add($"Row {row}: Qty must be a valid non-negative number.");
                continue;
            }
            if (!TryDate(dateCell, out var date))
            {
                issues.Add($"Row {row}: TLA DateTime is blank or invalid.");
                continue;
            }
            if (!TryDecimal(freightCell, out var freight) || freight <= 0)
            {
                issues.Add($"Row {row}: Freight must be a valid positive rate.");
                continue;
            }

            sourceRows.Add(new SourceRow(truck.ToUpperInvariant(), date, qty, freight));
        }

        if (issues.Count > 0)
            throw new InvalidDataException("Excel import mein data issues mile:\n" + string.Join("\n", issues.Take(12)));
        if (sourceRows.Count == 0)
            throw new InvalidDataException("bLine sheet mein koi valid freight rows nahi milin.");

        // Truck/date grouping is the approved trip definition; zero-ton groups are retained.
        var daily = sourceRows
            .GroupBy(r => r.Date)
            .OrderBy(g => g.Key)
            .Select(day =>
            {
                var tripGroups = day.GroupBy(r => r.Truck, StringComparer.OrdinalIgnoreCase).ToList();
                var tons = day.Sum(r => r.Qty);
                var actual = day.Sum(r => r.Qty * r.Freight);
                var combinedRate = tons > 0
                    ? actual / tons
                    : day.Average(r => r.Freight);
                var diesel = _auditReader.EffectiveRateOn(day.Key);
                decimal? hsd = diesel is double d && d > 0 ? Convert.ToDecimal(d, CultureInfo.InvariantCulture) : null;

                decimal marketExpectedRate = 0;
                decimal retailExpectedRate = 0;
                decimal marketExpected = 0;
                decimal retailExpected = 0;
                if (hsd is decimal fuel)
                {
                    marketExpectedRate = MarketBaseRate * (1m + ImpactFactor * (fuel - MarketBaseDiesel) / MarketBaseDiesel);
                    retailExpectedRate = RetailBaseRate * (1m + ImpactFactor * (fuel - RetailBaseDiesel) / RetailBaseDiesel);
                    // Round each daily segment total to whole rupees (same as the approved PDF script).
                    marketExpected = decimal.Round(marketExpectedRate * tons, 0, MidpointRounding.ToEven);
                    retailExpected = decimal.Round(retailExpectedRate * tons, 0, MidpointRounding.ToEven);
                }

                var marketActual = MarketActualRate * tons;
                var retailActual = actual - marketActual;
                return new FreightImpactDailyRow
                {
                    Date = day.Key,
                    Trips = tripGroups.Count,
                    Tonnage = tons,
                    DieselRate = hsd,
                    CombinedRate = combinedRate,
                    MarketActual = marketActual,
                    MarketExpectedRate = marketExpectedRate,
                    MarketExpected = marketExpected,
                    RetailActual = retailActual,
                    RetailExpectedRate = retailExpectedRate,
                    RetailExpected = retailExpected,
                    CombinedActual = actual,
                };
            }).ToList();

        return new FreightImpactReport
        {
            SourceFile = Path.GetFileName(workbookPath),
            FromDate = daily[0].Date,
            ToDate = daily[^1].Date,
            CombinedRate = daily.Where(r => r.Tonnage > 0).Sum(r => r.CombinedActual) /
                           Math.Max(1m, daily.Sum(r => r.Tonnage)),
            Rows = daily,
        };
    }

    public FlowDocument BuildDocument(FreightImpactReport report)
    {
        var doc = new FlowDocument
        {
            PageWidth = 1122,
            PageHeight = 793,
            PagePadding = new Thickness(24, 22, 24, 20),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = new FontFamily("Arial"),
            FontSize = 7,
            Foreground = new SolidColorBrush(Navy),
        };

        var header = new Table { CellSpacing = 0 };
        header.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        header.Columns.Add(new TableColumn { Width = new GridLength(250) });
        var headerRow = new TableRow();
        headerRow.Cells.Add(new TableCell(new Paragraph(new Run("BRIDGELINE GLOBAL LOGISTICS PVT LTD"))
        {
            FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0),
        }) { BorderBrush = new SolidColorBrush(Teal), BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(0, 0, 0, 7) });
        headerRow.Cells.Add(new TableCell(new Paragraph(new Run($"MONTH / YEAR: {report.FromDate:MMMM yyyy}"))
        {
            FontSize = 11, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, Margin = new Thickness(0),
        }) { BorderBrush = new SolidColorBrush(Teal), BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(0, 0, 0, 7) });
        header.RowGroups.Add(new TableRowGroup());
        header.RowGroups[0].Rows.Add(headerRow);
        doc.Blocks.Add(header);
        doc.Blocks.Add(new Paragraph(new Run("FREIGHT IMPACT — MARKET / RETAIL / COMBINED"))
        { FontSize = 9, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 5, 0, 5) });

        var kpis = new[]
        {
            ("TOTAL TRIPS", report.Trips.ToString("N0", CultureInfo.InvariantCulture)),
            ("TOTAL TONNAGE (MT)", Money(report.Tonnage)),
            ("ACTUAL FREIGHT (Rs)", Money(report.CombinedActual)),
            ("EXPECTED FREIGHT (Rs)", Money(report.CombinedExpected)),
            ("TOTAL DIFFERENCE (Rs)", Signed(report.CombinedDifference)),
        };
        var kpi = new Table { CellSpacing = 6 };
        for (var i = 0; i < 5; i++) kpi.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        var kpiRow = new TableRow();
        foreach (var item in kpis)
        {
            var cell = new TableCell { Background = new SolidColorBrush(item.Item1 == "TOTAL DIFFERENCE (Rs)" ? RedFill : LightBlue),
                Padding = new Thickness(5, 4, 5, 4), BorderBrush = new SolidColorBrush(item.Item1 == "TOTAL DIFFERENCE (Rs)" ? Red : Teal),
                BorderThickness = new Thickness(0, 2, 0, 0), TextAlignment = TextAlignment.Center };
            cell.Blocks.Add(new Paragraph(new Run(item.Item1)) { FontSize = 6, Margin = new Thickness(0) });
            cell.Blocks.Add(new Paragraph(new Run(item.Item2)) { FontSize = 10, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 3, 0, 0) });
            kpiRow.Cells.Add(cell);
        }
        kpi.RowGroups.Add(new TableRowGroup());
        kpi.RowGroups[0].Rows.Add(kpiRow);
        doc.Blocks.Add(kpi);

        doc.Blocks.Add(new Paragraph(new Run("FREIGHT RATE PERIOD SUMMARY"))
        { FontSize = 8, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 3) });
        var summary = new Table { CellSpacing = 0 };
        var summaryHeaders = new[] { "SEGMENT", "RATE / TON", "TRIPS", "TONNAGE", "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" };
        foreach (var _ in summaryHeaders) summary.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        var sg = new TableRowGroup();
        sg.Rows.Add(HeaderRow(summaryHeaders));
        sg.Rows.Add(SummaryRow("MARKET", MarketActualRate, report.Trips, report.Tonnage, report.MarketActual, report.MarketExpected, report.MarketDifference));
        var retailRate = report.Tonnage > 0 ? report.RetailActual / report.Tonnage : RetailActualRateFallback;
        sg.Rows.Add(SummaryRow("RETAIL", retailRate, report.Trips, report.Tonnage, report.RetailActual, report.RetailExpected, report.RetailDifference));
        sg.Rows.Add(SummaryRow("COMBINED", report.CombinedRate, report.Trips, report.Tonnage, report.CombinedActual, report.CombinedExpected, report.CombinedDifference));
        summary.RowGroups.Add(sg);
        doc.Blocks.Add(summary);

        doc.Blocks.Add(new Paragraph(new Run($"DATE-WISE FREIGHT DETAIL  |  {report.FromDate:dd-MMM-yyyy} to {report.ToDate:dd-MMM-yyyy}"))
        { FontSize = 8, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 3) });

        var detail = new Table { CellSpacing = 0 };
        var widths = new[] { .75, .45, .5, .55, .65, .65, .65, .65, .65, .65, .65, .65, .65, .65, .65, .65 };
        foreach (var w in widths) detail.Columns.Add(new TableColumn { Width = new GridLength(w, GridUnitType.Star) });
        var dg = new TableRowGroup();
        var groupHead = new TableRow();
        groupHead.Cells.Add(HeadCell("DATE"));
        groupHead.Cells.Add(HeadCell("TRIPS"));
        groupHead.Cells.Add(HeadCell("TON"));
        groupHead.Cells.Add(HeadCell("HSD"));
        groupHead.Cells.Add(HeadCell("MARKET", 4));
        groupHead.Cells.Add(HeadCell("RETAIL", 4));
        groupHead.Cells.Add(HeadCell("COMBINED", 4));
        dg.Rows.Add(groupHead);
        dg.Rows.Add(HeaderRow(new[] { "", "", "", "", "ACTUAL", "EXPECTED/T", "EXPECTED", "DIFF", "ACTUAL", "EXPECTED/T", "EXPECTED", "DIFF", "ACTUAL", "EXPECTED/T", "EXPECTED", "DIFF" }));
        foreach (var row in report.Rows)
        {
            var tr = new TableRow();
            tr.Cells.Add(BodyCell(row.Date.ToString("dd-MMM", CultureInfo.InvariantCulture), left: true));
            tr.Cells.Add(BodyCell(row.Trips.ToString("N0", CultureInfo.InvariantCulture)));
            tr.Cells.Add(BodyCell(Money(row.Tonnage)));
            tr.Cells.Add(BodyCell(row.DieselRate is decimal d ? Money(d) : "—"));
            tr.Cells.Add(BodyCell(Money(row.MarketActual)));
            tr.Cells.Add(RateCell(row.MarketExpectedRate, MarketActualRate));
            tr.Cells.Add(BodyCell(Money(row.MarketExpected)));
            tr.Cells.Add(DifferenceCell(row.MarketDifference));
            tr.Cells.Add(BodyCell(Money(row.RetailActual)));
            tr.Cells.Add(RateCell(row.RetailExpectedRate, row.Tonnage > 0 ? row.RetailActual / row.Tonnage : RetailActualRateFallback));
            tr.Cells.Add(BodyCell(Money(row.RetailExpected)));
            tr.Cells.Add(DifferenceCell(row.RetailDifference));
            tr.Cells.Add(BodyCell(Money(row.CombinedActual)));
            tr.Cells.Add(RateCell(row.CombinedExpectedRate, row.CombinedRate));
            tr.Cells.Add(BodyCell(Money(row.CombinedExpected)));
            tr.Cells.Add(DifferenceCell(row.CombinedDifference));
            dg.Rows.Add(tr);
        }
        detail.RowGroups.Add(dg);
        doc.Blocks.Add(detail);
        doc.Blocks.Add(new Paragraph(new Run("Difference = Expected − Actual. Red = shortfall; Green = excess received. Expected/T is compared with the corresponding actual segment rate. HSD values are read from the local approved fuel-rate history."))
        { FontSize = 6, Foreground = new SolidColorBrush(Color.FromRgb(90, 105, 115)), Margin = new Thickness(0, 5, 0, 0) });
        if (report.MissingDieselDays > 0)
            doc.Blocks.Add(new Paragraph(new Run($"Note: {report.MissingDieselDays} day(s) had no saved HSD rate; expected values are left blank for those dates."))
            { FontSize = 6, Foreground = new SolidColorBrush(Red), Margin = new Thickness(0, 2, 0, 0) });

        return doc;
    }

    private static int FindHeaderRow(IXLWorksheet sheet)
    {
        for (var row = 1; row <= Math.Min(10, sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var values = Enumerable.Range(1, Math.Max(4, sheet.LastColumnUsed()?.ColumnNumber() ?? 4))
                .Select(c => sheet.Cell(row, c).GetString().Trim()).ToArray();
            if (values.Any(v => v.Equals("Truck #", StringComparison.OrdinalIgnoreCase)) &&
                values.Any(v => v.Equals("Qty", StringComparison.OrdinalIgnoreCase)) &&
                values.Any(v => v.Equals("TLA DateTime", StringComparison.OrdinalIgnoreCase)) &&
                values.Any(v => v.Equals("Freight", StringComparison.OrdinalIgnoreCase)))
                return row;
        }
        throw new InvalidDataException("bLine sheet mein required headers nahi mile: Truck #, Qty, TLA DateTime, Freight.");
    }

    private static (int Truck, int Qty, int Date, int Freight) FindColumns(IXLWorksheet sheet, int headerRow)
    {
        var map = Enumerable.Range(1, sheet.LastColumnUsed()?.ColumnNumber() ?? 4)
            .ToDictionary(c => sheet.Cell(headerRow, c).GetString().Trim(), c => c, StringComparer.OrdinalIgnoreCase);
        return (map["Truck #"], map["Qty"], map["TLA DateTime"], map["Freight"]);
    }

    private static bool TryDecimal(IXLCell cell, out decimal value)
    {
        if (cell.TryGetValue<decimal>(out value)) return true;
        var raw = cell.GetString().Trim().Replace(",", "");
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryDate(IXLCell cell, out DateOnly date)
    {
        if (cell.TryGetValue<DateTime>(out var dt))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }
        var raw = cell.GetString().Trim();
        foreach (var format in new[] { "dd/MM/yy", "d/M/yy", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy" })
        {
            if (DateTime.TryParseExact(raw, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                date = DateOnly.FromDateTime(dt);
                return true;
            }
        }
        date = default;
        return false;
    }

    private static TableRow HeaderRow(string[] labels)
    {
        var row = new TableRow();
        foreach (var label in labels) row.Cells.Add(HeadCell(label));
        return row;
    }

    private static TableCell HeadCell(string label, int span = 1) => new(new Paragraph(new Run(label))
    { FontSize = 5.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0), TextAlignment = TextAlignment.Center })
    { ColumnSpan = span, Background = new SolidColorBrush(Teal), Padding = new Thickness(2, 2, 2, 2), BorderBrush = Brushes.White, BorderThickness = new Thickness(0, 0, .4, .4) };

    private static TableCell BodyCell(string value, bool left = false) => new(new Paragraph(new Run(value))
    { FontSize = 5.4, Margin = new Thickness(0), TextAlignment = left ? TextAlignment.Left : TextAlignment.Right })
    { Padding = new Thickness(2, 2, 2, 2), BorderBrush = new SolidColorBrush(Border), BorderThickness = new Thickness(0, 0, 0, .35) };

    private static TableCell RateCell(decimal expected, decimal actual) => new(new Paragraph(new Run(expected == 0 ? "—" : expected.ToString("N2", CultureInfo.InvariantCulture)))
    { FontSize = 5.4, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, Margin = new Thickness(0), Foreground = expected > actual ? new SolidColorBrush(Red) : expected < actual ? new SolidColorBrush(Green) : new SolidColorBrush(Navy) })
    { Background = new SolidColorBrush(expected == 0 ? Colors.White : expected > actual ? RedFill : expected < actual ? GreenFill : Colors.White), Padding = new Thickness(2), BorderBrush = new SolidColorBrush(Border), BorderThickness = new Thickness(0, 0, 0, .35) };

    private static TableCell DifferenceCell(decimal value) => new(new Paragraph(new Run(Signed(value)))
    { FontSize = 5.4, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right, Margin = new Thickness(0), Foreground = new SolidColorBrush(value > 0 ? Red : value < 0 ? Green : Navy) })
    { Padding = new Thickness(2), BorderBrush = new SolidColorBrush(Border), BorderThickness = new Thickness(0, 0, 0, .35) };

    private static TableRow SummaryRow(string segment, decimal rate, int trips, decimal tons, decimal actual, decimal expected, decimal diff)
    {
        var row = new TableRow();
        row.Cells.Add(BodyCell(segment, left: true));
        row.Cells.Add(BodyCell(rate.ToString("N2", CultureInfo.InvariantCulture)));
        row.Cells.Add(BodyCell(trips.ToString("N0", CultureInfo.InvariantCulture)));
        row.Cells.Add(BodyCell(Money(tons)));
        row.Cells.Add(BodyCell(Money(actual)));
        row.Cells.Add(BodyCell(Money(expected)));
        row.Cells.Add(DifferenceCell(diff));
        return row;
    }

    private static string Money(decimal value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Signed(decimal value) => (value > 0 ? "+" : value < 0 ? "-" : "") + Money(Math.Abs(value));
    private sealed record SourceRow(string Truck, DateOnly Date, decimal Qty, decimal Freight);
}
