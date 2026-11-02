using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;

namespace BGLFreightFuel.Services.Printing;

/// <summary>Print language — approved Daywise PDF template ke dono variants (ur/en).</summary>
public enum PrintLanguage { English, Urdu }

public interface IDailyImpactPrintService
{
    /// <summary>Approved Daywise PDF template (BGL_Daywise_PDF_Final_Source) ka WPF print replica:
    /// A3 landscape, logo header + month/year, 5 KPI boxes, Freight Rate Period Summary,
    /// day tables (1–15 / 16–end), monthly total, red/green shortfall/excess.</summary>
    FlowDocument Build(DailyImpactReport report, PrintLanguage language);
}

/// <summary>
/// Display-only print renderer — generate_pdf.py ke design rules ka WPF port:
/// calculations yahan NAHI hotin (DailyImpactReader/IFreightCalculator se aati hain),
/// missing days empty rehte hain (koi synthesis nahi), integers par trailing .00 nahi,
/// shortfall (Expected &gt; Actual) RED, excess GREEN (template rule 6).
/// </summary>
public class DailyImpactPrintService : IDailyImpactPrintService
{
    // Template palette (generate_pdf.py CSS se exact)
    private static readonly Color InkColor = (Color)ColorConverter.ConvertFromString("#133953");
    private static readonly Color HeaderLine = (Color)ColorConverter.ConvertFromString("#0875AA");
    private static readonly Color ThBackground = (Color)ColorConverter.ConvertFromString("#106B91");
    private static readonly Color CellBorder = (Color)ColorConverter.ConvertFromString("#C0D6DF");
    private static readonly Color EvenRow = (Color)ColorConverter.ConvertFromString("#EAF4FA");
    private static readonly Color KpiBackground = (Color)ColorConverter.ConvertFromString("#E8F4FA");
    private static readonly Color KpiBorder = (Color)ColorConverter.ConvertFromString("#0A7BAA");
    private static readonly Color KpiRedBackground = (Color)ColorConverter.ConvertFromString("#FFF1F1");
    private static readonly Color KpiRedBorder = (Color)ColorConverter.ConvertFromString("#CF5757");
    private static readonly Color ShortfallRed = (Color)ColorConverter.ConvertFromString("#BB1515");
    private static readonly Color ExcessGreen = (Color)ColorConverter.ConvertFromString("#087B32");
    private static readonly Color DateBlue = (Color)ColorConverter.ConvertFromString("#145576");
    private static readonly Color TotalBackground = (Color)ColorConverter.ConvertFromString("#E2EDF3");
    private static readonly Color TotalBorder = (Color)ColorConverter.ConvertFromString("#126E97");
    private static readonly Color FooterGray = (Color)ColorConverter.ConvertFromString("#667987");

    private const string PsSourceUrl = "https://psopk.com/fuel-prices/pol/archives";

    private static readonly string[] UrduMonths =
    { "جنوری", "فروری", "مارچ", "اپریل", "مئی", "جون", "جولائی", "اگست", "ستمبر", "اکتوبر", "نومبر", "دسمبر" };

    private readonly IFreightAuditReader _auditReader;

    public DailyImpactPrintService(IFreightAuditReader auditReader)
    {
        _auditReader = auditReader;
    }

    // Template TR labels (translate-only rule) — Daily Impact fields ke sath adapted.
    private static (string[] Kpis, string Section, string[] Heads, string[] DayHeads, string MonthYear, string Total, string Range, string Note, string Company) Labels(PrintLanguage lang) =>
        lang == PrintLanguage.Urdu
            ? (new[] { "دن پرنٹ ہوئے", "تازہ ڈیزل (روپے/لیٹر)", "موجودہ فریٹ (روپے)", "تجویز کردہ فریٹ (روپے)", "کل فرق (روپے)" },
               "فریٹ ریٹ کی تفصیل",
               new[] { "تاریخوں کا دورانیہ", "فی ٹن ریٹ", "چکر", "ٹن", "اصل کل فریٹ", "متوقع کل فریٹ", "کل فرق" },
               new[] { "تاریخ", "ڈیزل روپے/لیٹر", "موجودہ ریٹ", "مارکیٹ", "ریٹیل", "تجویز کردہ", "فرق", "سٹیٹس" },
               "مہینہ / سال", "ماہانہ کل", "دن {0} تا {1}",
               "سرخ: فریٹ کی کمی؛ سبز: اضافی وصولی۔",
               "بریج لائن گلوبل لاجسٹکس پرائیویٹ لمیٹڈ")
            : (new[] { "DAYS PRINTED", "LATEST DIESEL (Rs/L)", "ACTUAL FREIGHT (Rs)", "RECOMMENDED FREIGHT (Rs)", "TOTAL DIFFERENCE (Rs)" },
               "FREIGHT RATE PERIOD SUMMARY",
               new[] { "DATE RANGE", "RATE / TON", "TRIPS", "TONNAGE", "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" },
               new[] { "DATE", "DIESEL RS/L", "CURRENT RATE", "CALC. MARKET", "CALC. RETAIL", "RECOMMENDED", "IMPACT", "STATUS" },
               "MONTH / YEAR", "MONTHLY TOTAL", "DAYS {0}–{1}",
               "Red: freight shortfall; green: excess received.",
               "BRIDGELINE GLOBAL LOGISTICS PVT LTD");

    public FlowDocument Build(DailyImpactReport report, PrintLanguage language)
    {
        var t = Labels(language);
        var ur = language == PrintLanguage.Urdu;
        var ink = new SolidColorBrush(InkColor);

        var reportDate = report.ReportDate ?? DateOnly.FromDateTime(DateTime.Today);
        var monthName = ur ? UrduMonths[reportDate.Month - 1] : reportDate.ToString("MMMM", CultureInfo.InvariantCulture);
        var monthLabel = $"{monthName} {reportDate.Year}";
        var daysInMonth = DateTime.DaysInMonth(reportDate.Year, reportDate.Month);

        // Sirf isi mahine ki rows — reader window mahine se pehle bhi shuru ho sakti hai
        // (day-of-month keys ka collision aur galat totals dono se bachne ke liye).
        var monthRows = report.Rows
            .Where(r => r.Date.Year == reportDate.Year && r.Date.Month == reportDate.Month)
            .ToList();
        var monthReport = new DailyImpactReport
        {
            ReportDate = reportDate,
            LatestDiesel = monthRows.Count > 0 ? monthRows[^1].DieselRate : null,
            WindowDays = report.WindowDays,
            Rows = monthRows,
        };
        report = monthReport;

        var doc = new FlowDocument
        {
            PageWidth = 1587, // A3 landscape @96dpi (420mm)
            PageHeight = 1122, // 297mm
            PagePadding = new Thickness(53, 45, 53, 45),
            Foreground = ink,
            FontFamily = new FontFamily(ur ? "Noto Naskh Arabic, Urdu Typesetting, Arial" : "Arial"),
            FlowDirection = ur ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            ColumnWidth = double.PositiveInfinity,
        };

        // ===== Header: logo + company | MONTH/YEAR + title (border-bottom 3px #0875AA) =====
        var header = new Table { CellSpacing = 0 };
        header.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        header.Columns.Add(new TableColumn { Width = new GridLength(420) });
        var hRow = new TableRowGroup();
        var hr = new TableRow();
        var logoCell = new TableCell { BorderBrush = new SolidColorBrush(HeaderLine), BorderThickness = new Thickness(0, 0, 0, 3), Padding = new Thickness(0, 0, 10, 8) };
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/company-logo.png");
            bmp.EndInit();
            var logo = new Image { Source = bmp, Width = 76, Height = 68, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 12, 0) };
            logoCell.Blocks.Add(new Paragraph(new InlineUIContainer(logo)) { Margin = new Thickness(0) });
        }
        catch { /* logo missing — header text-only (display-only rule, no invention) */ }

        var companyPara = new Paragraph(new Run(t.Company))
        {
            FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0),
        };
        logoCell.Blocks.Add(companyPara);

        var metaCell = new TableCell { BorderBrush = new SolidColorBrush(HeaderLine), BorderThickness = new Thickness(0, 0, 0, 3), Padding = new Thickness(0, 0, 0, 8) };
        metaCell.Blocks.Add(new Paragraph(new Run($"{t.MonthYear}: {monthLabel}")) { FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0), TextAlignment = TextAlignment.Right });
        metaCell.Blocks.Add(new Paragraph(new Run("DATE-WISE FREIGHT & DIFFERENCE")) { FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 5, 0, 0), TextAlignment = TextAlignment.Right });

        hr.Cells.Add(logoCell);
        hr.Cells.Add(metaCell);
        hRow.Rows.Add(hr);
        header.RowGroups.Add(hRow);
        doc.Blocks.Add(header);
        doc.Blocks.Add(new Paragraph { Margin = new Thickness(0, 8, 0, 0) });

        // ===== KPI strip (4 blue + red last) =====
        var kpiData = BuildKpis(report);
        var kpiTable = KpiTable(t.Kpis, kpiData);
        doc.Blocks.Add(kpiTable);
        doc.Blocks.Add(new Paragraph { Margin = new Thickness(0, 10, 0, 0) });

        // ===== Freight Rate Period Summary (freight revisions — one record = one row) =====
        doc.Blocks.Add(new Paragraph(new Run(t.Section)) { FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 8) });
        doc.Blocks.Add(BuildPeriodSummaryTable(t.Heads));

        doc.Blocks.Add(new Paragraph { Margin = new Thickness(0, 10, 0, 0) });

        // ===== Day tables: 1–15 | 16–end (template split rule) =====
        var firstEnd = Math.Min(15, reportDate.Day);
        var wrap = new Table { CellSpacing = 12 };
        wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        var wrapGroup = new TableRowGroup();
        var wrapRow = new TableRow();

        var leftCell = new TableCell { Padding = new Thickness(0) };
        leftCell.Blocks.Add(new Paragraph(new Run(string.Format(CultureInfo.InvariantCulture, t.Range, 1, firstEnd))) { FontSize = 19, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5), TextAlignment = TextAlignment.Center });
        leftCell.Blocks.Add(BuildDayTable(t.DayHeads, report, 1, firstEnd));
        wrapRow.Cells.Add(leftCell);

        if (reportDate.Day >= 16)
        {
            var rightCell = new TableCell { Padding = new Thickness(0) };
            rightCell.Blocks.Add(new Paragraph(new Run(string.Format(CultureInfo.InvariantCulture, t.Range, 16, reportDate.Day))) { FontSize = 19, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5), TextAlignment = TextAlignment.Center });
            rightCell.Blocks.Add(BuildDayTable(t.DayHeads, report, 16, reportDate.Day));
            wrapRow.Cells.Add(rightCell);
        }
        else
        {
            wrapRow.Cells.Add(new TableCell { Padding = new Thickness(0) });
        }

        wrapGroup.Rows.Add(wrapRow);
        wrap.RowGroups.Add(wrapGroup);
        doc.Blocks.Add(wrap);

        // ===== Monthly total + footer note =====
        var totalImpact = report.Rows.Sum(r => r.Calc.Impact);
        var totalPara = new Paragraph(new Run($"{t.Total}: {WtPrintMoney(totalImpact)}"))
        {
            FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 13, 0, 0),
            Padding = new Thickness(15, 10, 15, 10),
            Background = new SolidColorBrush(TotalBackground),
            BorderBrush = new SolidColorBrush(TotalBorder),
            BorderThickness = new Thickness(0, 2, 0, 0),
        };
        doc.Blocks.Add(totalPara);

        doc.Blocks.Add(new Paragraph(new Run(t.Note)) { FontSize = 12, Foreground = new SolidColorBrush(FooterGray), Margin = new Thickness(0, 8, 0, 0) });
        doc.Blocks.Add(new Paragraph(new Run($"HSD Source: PSO POL Archives — {PsSourceUrl} (carry-forward days marked)")) { FontSize = 11, Foreground = new SolidColorBrush(FooterGray), Margin = new Thickness(0, 4, 0, 0) });

        return doc;
    }

    private static string[] BuildKpis(DailyImpactReport report)
    {
        var days = report.Rows.Count.ToString(CultureInfo.InvariantCulture);
        var latestDiesel = report.LatestDiesel is double d ? WtPrintMoney(d) : "";
        var settings = CalculationSettings.ApprovedDefaults;
        var actual = WtPrintMoney(settings.CurrentTotal);
        var recommended = report.Rows.Count > 0 ? WtPrintMoney(report.Rows[^1].Calc.Recommended) : "";
        var net = report.Rows.Count > 0 ? WtPrintMoney(report.Rows[^1].Calc.Impact) : "";
        return new[] { days, latestDiesel, actual, recommended, net };
    }

    /// <summary>WtPrintMoney — template format_amount: whole rupees par .00 nahi, paisa ho to 2dp.</summary>
    internal static string WtPrintMoney(double value)
    {
        var rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (rounded == Math.Floor(rounded))
        {
            return Math.Abs(rounded) >= 1000
                ? rounded.ToString("N0", CultureInfo.InvariantCulture)
                : rounded.ToString("0", CultureInfo.InvariantCulture);
        }

        return rounded.ToString("N2", CultureInfo.InvariantCulture);
    }

    private static Table KpiTable(string[] labels, string[] values)
    {
        var table = new Table { CellSpacing = 12 };
        for (var i = 0; i < 5; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }

        var group = new TableRowGroup();
        var row = new TableRow();
        for (var i = 0; i < 5; i++)
        {
            var isRed = i == 4;
            var cell = new TableCell
            {
                Background = new SolidColorBrush(isRed ? KpiRedBackground : KpiBackground),
                BorderBrush = new SolidColorBrush(isRed ? KpiRedBorder : KpiBorder),
                BorderThickness = new Thickness(0, 3, 0, 0),
                Padding = new Thickness(8, 8, 8, 8),
                TextAlignment = TextAlignment.Center,
            };
            cell.Blocks.Add(new Paragraph(new Run(labels[i])) { FontSize = 14, Margin = new Thickness(0), Foreground = new SolidColorBrush(InkColor) });
            cell.Blocks.Add(new Paragraph(new Run(values[i])) { FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0), Foreground = new SolidColorBrush(InkColor) });
            row.Cells.Add(cell);
        }

        group.Rows.Add(row);
        table.RowGroups.Add(group);
        return table;
    }

    /// <summary>Period summary — freight revisions (one record = one row). Expected/Difference sirf
    /// confirmed basis wali rows par (AuditEngine, web audit engine se) — warna — (invent nahi).</summary>
    private Table BuildPeriodSummaryTable(string[] heads)
    {
        var table = new Table { CellSpacing = 0 };
        for (var i = 0; i < 7; i++)
        {
            table.Columns.Add(new TableColumn());
        }

        var group = new TableRowGroup();
        group.Rows.Add(HeaderRow(heads));
        var snapshot = _auditReader.Read(50);

        // Pehle periods jama karo (weighted rate ke liye days chahiye)
        var periods = new List<(DateOnly Start, DateOnly End, double Total, bool HasBasis, double Expected, double Diff)>();
        for (var i = 0; i < snapshot.Freight.Count; i++)
        {
            var f = snapshot.Freight[i];
            var next = i + 1 < snapshot.Freight.Count ? snapshot.Freight[i + 1].Date : (DateOnly?)null;
            var rangeEnd = next is DateOnly n ? n.AddDays(-1) : DateOnly.FromDateTime(DateTime.Today);
            if (rangeEnd < f.Date) rangeEnd = f.Date;
            var audit = AuditEngine.Build(f, 50);
            var hasBasis = f.Basis is not null;
            periods.Add((f.Date, rangeEnd, f.NewFreight, hasBasis,
                audit.ExpectedNewFreight ?? 0, audit.ActualFreight - (audit.ExpectedNewFreight ?? 0)));
        }

        foreach (var p in periods)
        {
            var range = $"{FreightAuditReader.Fmt(p.Start)} → {FreightAuditReader.Fmt(p.End)}";
            var expected = p.HasBasis ? WtPrintMoney(p.Expected) : "—";
            var diff = p.HasBasis ? WtPrintMoney(p.Diff) : "—";

            var row = new TableRow();
            row.Cells.Add(BodyCell(range, bold: false));
            row.Cells.Add(BodyCell(WtPrintMoney(p.Total)));
            row.Cells.Add(BodyCell("—"));
            row.Cells.Add(BodyCell("—"));
            row.Cells.Add(BodyCell(WtPrintMoney(p.Total)));
            row.Cells.Add(BodyCell(expected));
            row.Cells.Add(DiffCell(p.HasBasis ? p.Diff : null, diff));
            group.Rows.Add(row);
        }

        // TOTAL row — weighted rate: har period ka rate us ke dinon se weighted
        // (lamba period zyada weight — workbook ke period coverage jaisa)
        double weightedSum = 0, daysSum = 0;
        foreach (var p in periods)
        {
            var days = p.End.DayNumber - p.Start.DayNumber + 1;
            weightedSum += p.Total * days;
            daysSum += days;
        }

        var weightedRate = daysSum > 0 ? weightedSum / daysSum : 0;
        var totalLabel = heads.Length == 7 ? "TOTAL (weighted rate)" : "ٹوٹل (weighted rate)";
        var totalRow = new TableRow();
        totalRow.Cells.Add(TotalCell(totalLabel, bold: true));
        totalRow.Cells.Add(TotalCell(WtPrintMoney(weightedRate)));
        for (var i = 2; i < 7; i++)
        {
            totalRow.Cells.Add(TotalCell(""));
        }

        group.Rows.Add(totalRow);
        table.RowGroups.Add(group);
        return table;
    }

    private Table BuildDayTable(string[] heads, DailyImpactReport report, int fromDay, int toDay)
    {
        var table = new Table { CellSpacing = 0 };
        for (var i = 0; i < 8; i++)
        {
            table.Columns.Add(new TableColumn());
        }

        var group = new TableRowGroup();
        group.Rows.Add(HeaderRow(heads));

        var byDay = report.Rows.ToDictionary(r => r.Date.Day);
        var settings = CalculationSettings.ApprovedDefaults;
        for (var day = fromDay; day <= toDay; day++)
        {
            var row = new TableRow();
            row.Cells.Add(DateCell(day.ToString(CultureInfo.InvariantCulture)));
            if (byDay.TryGetValue(day, out var r))
            {
                row.Cells.Add(BodyCell(WtPrintMoney(r.DieselRate)));
                row.Cells.Add(BodyCell(WtPrintMoney(settings.CurrentTotal)));
                row.Cells.Add(BodyCell(WtPrintMoney(r.Calc.CalculatedMarket)));
                row.Cells.Add(BodyCell(WtPrintMoney(r.Calc.CalculatedRetail)));
                row.Cells.Add(BodyCell(WtPrintMoney(r.Calc.Recommended)));
                row.Cells.Add(ImpactCell(r.Calc.Impact));
                row.Cells.Add(BodyCell(r.IsCarryForward ? "Carry-forward" : "Official", small: true));
            }
            else
            {
                for (var i = 0; i < 7; i++)
                {
                    row.Cells.Add(BodyCell("")); // missing record — visually empty (template rule 5)
                }
            }

            var index = day - fromDay;
            if (index % 2 == 1)
            {
                foreach (var c in row.Cells)
                {
                    c.Background = new SolidColorBrush(EvenRow);
                }
            }

            group.Rows.Add(row);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private static TableRow HeaderRow(string[] heads)
    {
        var row = new TableRow();
        foreach (var h in heads)
        {
            row.Cells.Add(new TableCell
            {
                Background = new SolidColorBrush(ThBackground),
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Padding = new Thickness(4, 7, 4, 7),
                BorderBrush = new SolidColorBrush(CellBorder),
                BorderThickness = new Thickness(1),
            }.WithParagraph(h));
        }

        return row;
    }

    private static TableCell BodyCell(string text, bool bold = false, bool small = false) => new TableCell
    {
        FontSize = small ? 10.5 : 11.5,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        TextAlignment = TextAlignment.Center,
        Padding = new Thickness(3, 6, 3, 6),
        BorderBrush = new SolidColorBrush(CellBorder),
        BorderThickness = new Thickness(1),
    }.WithParagraph(text);

    private static TableCell DateCell(string text) => new TableCell
    {
        FontSize = 13,
        FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(DateBlue),
        TextAlignment = TextAlignment.Center,
        Padding = new Thickness(3, 6, 3, 6),
        BorderBrush = new SolidColorBrush(CellBorder),
        BorderThickness = new Thickness(1),
    }.WithParagraph(text);

    /// <summary>Impact (Current − Recommended): negative = shortfall RED, positive = excess GREEN, zero neutral.</summary>
    private static TableCell ImpactCell(double impact)
    {
        var color = impact < 0 ? ShortfallRed : impact > 0 ? ExcessGreen : InkColor;
        return new TableCell
        {
            FontSize = 11.5,
            FontWeight = impact == 0 ? FontWeights.Normal : FontWeights.Bold,
            Foreground = new SolidColorBrush(color),
            TextAlignment = TextAlignment.Center,
            Padding = new Thickness(3, 6, 3, 6),
            BorderBrush = new SolidColorBrush(CellBorder),
            BorderThickness = new Thickness(1),
        }.WithParagraph(impact == 0 ? "0" : (impact > 0 ? "+" : "-") + WtPrintMoney(Math.Abs(impact)));
    }

    private static TableCell DiffCell(double? diff, string text)
    {
        var color = diff is null ? InkColor : diff < 0 ? ShortfallRed : diff > 0 ? ExcessGreen : InkColor;
        return new TableCell
        {
            FontSize = 11.5,
            FontWeight = diff is null or 0 ? FontWeights.Normal : FontWeights.Bold,
            Foreground = new SolidColorBrush(color),
            TextAlignment = TextAlignment.Center,
            Padding = new Thickness(3, 6, 3, 6),
            BorderBrush = new SolidColorBrush(CellBorder),
            BorderThickness = new Thickness(1),
        }.WithParagraph(text);
    }

    private static TableCell TotalCell(string text, bool bold = true) => new TableCell
    {
        FontSize = 13,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Background = new SolidColorBrush(TotalBackground),
        TextAlignment = TextAlignment.Center,
        Padding = new Thickness(6, 8, 6, 8),
        BorderBrush = new SolidColorBrush(CellBorder),
        BorderThickness = new Thickness(1),
    }.WithParagraph(text);
}

internal static class PrintCellExtensions
{
    public static TableCell WithParagraph(this TableCell cell, string text)
    {
        cell.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0) });
        return cell;
    }
}
