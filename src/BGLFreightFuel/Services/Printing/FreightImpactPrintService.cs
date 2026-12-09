using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BGLFreightFuel.Models;
using BGLFreightFuel.Services.Calculation;

namespace BGLFreightFuel.Services.Printing;

/// <summary>Freight Impact report ka layout: ek combined rate, ya Market / Retail alag alag.</summary>
public enum FreightImpactLayout { Combined, MarketRetailSplit }

/// <summary>Kagaz ka size. Sab fonts/paddings isi se scale hote hain, isliye layout dono par ek page par aata hai.</summary>
public enum FreightImpactPageSize { A4Landscape, A3Landscape }

public interface IFreightImpactPrintService
{
    /// <summary>Approved Daywise PDF look ka FlowDocument — screen preview aur print dono isi se.
    /// showTrips = false ho to PDF me TRIPS column/card nahi aata (trips optional display).</summary>
    FlowDocument Build(FreightImpactReport report, FreightImpactLayout layout, FreightImpactPageSize pageSize, bool showTrips = true);
}

/// <summary>
/// Display-only renderer: koi calculation nahi (FreightImpactService se aati hai). Missing HSD wale din
/// "—" dikhate hain, koi value invent nahi hoti. Shortfall (Actual < Expected) RED, excess received (Actual > Expected) GREEN.
/// </summary>
public class FreightImpactPrintService : IFreightImpactPrintService
{
    public FlowDocument Build(FreightImpactReport report, FreightImpactLayout layout, FreightImpactPageSize pageSize, bool showTrips = true) =>
        new DocumentBuilder(report, layout, pageSize, showTrips).Build();

    private sealed class DocumentBuilder
    {
        // Palette — DailyImpactPrintService / approved template ke same colors.
        private static readonly Color Ink = Hex("#133953");
        private static readonly Color HeaderLine = Hex("#0875AA");
        private static readonly Color ThBackground = Hex("#106B91");
        private static readonly Color Amber = Hex("#A8510F");
        private static readonly Color CellBorder = Hex("#C0D6DF");
        private static readonly Color EvenRow = Hex("#EAF4FA");
        private static readonly Color KpiBlue = Hex("#E8F4FA");
        private static readonly Color KpiBlueBorder = Hex("#0A7BAA");
        private static readonly Color KpiRed = Hex("#FFF1F1");
        private static readonly Color KpiRedBorder = Hex("#CF5757");
        private static readonly Color KpiGreen = Hex("#EAF6EE");
        private static readonly Color KpiGreenBorder = Hex("#3F9B5B");
        private static readonly Color Red = Hex("#BB1515");
        private static readonly Color Green = Hex("#087B32");
        private static readonly Color RateRedBox = Hex("#F6C9C9");
        private static readonly Color RateRedText = Hex("#9B1C1C");
        private static readonly Color RateGreenBox = Hex("#C8E8CF");
        private static readonly Color DateBlue = Hex("#145576");
        private static readonly Color TotalBackground = Hex("#E2EDF3");
        private static readonly Color TotalBorder = Hex("#126E97");
        private static readonly Color FooterGray = Hex("#667987");

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly FreightImpactReport _report;
        private readonly bool _split;
        private readonly bool _trips;
        private readonly double _width;
        private readonly double _height;
        private readonly double _k;
        private readonly CalculationSettings _settings = CalculationSettings.ApprovedDefaults;

        public DocumentBuilder(FreightImpactReport report, FreightImpactLayout layout, FreightImpactPageSize pageSize, bool showTrips)
        {
            _report = report;
            _trips = showTrips;
            _split = layout == FreightImpactLayout.MarketRetailSplit && report.SplitAvailable;
            (_width, _height) = pageSize == FreightImpactPageSize.A3Landscape
                ? (1587.0, 1122.0)   // 420 x 297 mm @96dpi
                : (1123.0, 794.0);   // 297 x 210 mm @96dpi
            _k = _width / 1587.0;
        }

        private double F(double v) => v * _k;

        private static Color Hex(string value) => (Color)ColorConverter.ConvertFromString(value);

        private static SolidColorBrush Brush(Color c) => new(c);

        // ------------------------------------------------------------------
        // Document
        // ------------------------------------------------------------------

        public FlowDocument Build()
        {
            var doc = new FlowDocument
            {
                PageWidth = _width,
                PageHeight = _height,
                PagePadding = new Thickness(F(53), F(27), F(53), F(27)),
                Foreground = Brush(Ink),
                FontFamily = new FontFamily("Arial"),
                ColumnWidth = double.PositiveInfinity,
            };

            doc.Blocks.Add(BuildHeader());
            doc.Blocks.Add(Spacer(5));
            doc.Blocks.Add(BuildKpis());
            doc.Blocks.Add(Spacer(5));

            if (!_split)
            {
                // Split layout me jagah bachane ke liye summary table nahi — KPI cards me totals maujood hain.
                doc.Blocks.Add(new Paragraph(new Run("FREIGHT RATE PERIOD SUMMARY"))
                {
                    FontSize = F(21), FontWeight = FontWeights.Bold, Margin = new Thickness(0, F(3), 0, F(2)),
                });
                doc.Blocks.Add(BuildPeriodSummary());
                // Market / Retail breakdown table (combined layout me bhi dikhe)
                if (_report.SplitAvailable)
                {
                    doc.Blocks.Add(Spacer(5));
                    doc.Blocks.Add(BuildPeriodSummaryMarketRetail());
                }
                doc.Blocks.Add(Spacer(8));
                doc.Blocks.Add(BuildHalves());
            }
            else
            {
                doc.Blocks.Add(BuildSplitTable());
            }

            doc.Blocks.Add(new Paragraph(new Run(TotalLine()))
            {
                FontSize = F(16), FontWeight = FontWeights.Bold, Margin = new Thickness(0, F(6), 0, 0),
                Padding = new Thickness(F(15), F(5), F(15), F(5)),
                Background = Brush(TotalBackground),
                BorderBrush = Brush(TotalBorder),
                BorderThickness = new Thickness(0, F(2), 0, 0),
            });

            doc.Blocks.Add(new Paragraph(new Run(
                "Expected / T box: red = above the actual rate (freight shortfall); green = below it. " +
                "Diff. = Actual - Expected (green = excess received, red = shortfall). " +
                "Expected rate = BGL 50% diesel formula: Market Rs 3,128 (HSD base 403.32) + Retail Rs 500 (HSD base 255.14)."))
            {
                FontSize = F(11.5), Foreground = Brush(FooterGray), Margin = new Thickness(0, F(5), 0, 0),
            });

            var missing = _report.MissingHsdDates;
            if (missing.Count > 0)
            {
                var list = string.Join(", ", missing.Take(10).Select(d => d.ToString("dd-MMM", Inv)));
                doc.Blocks.Add(new Paragraph(new Run(
                    $"NOTE: HSD rate database me nahi hai ({missing.Count} din: {list}{(missing.Count > 10 ? " ..." : "")}) — " +
                    "in dinon ka expected freight calculate nahi kiya gaya, totals me shamil nahi."))
                {
                    FontSize = F(12), FontWeight = FontWeights.Bold, Foreground = Brush(Red), Margin = new Thickness(0, F(4), 0, 0),
                });
            }

            return doc;
        }

        private Paragraph Spacer(double points) => new() { FontSize = 1, Margin = new Thickness(0, F(points), 0, 0) };

        private string TotalLine() =>
            $"MONTHLY TOTAL:  {(_trips ? $"{_report.Trips} Trips | " : "")}{N0(_report.Tons)} MT | " +
            $"Actual Rs {N0(_report.ActualAmount)} | Expected Rs {N0(_report.ExpectedAmount)} | Difference Rs {Diff(_report.Difference)}";

        // ------------------------------------------------------------------
        // Header + KPI
        // ------------------------------------------------------------------

        private Table BuildHeader()
        {
            var header = new Table { CellSpacing = 0 };
            // NOTE: FlowDocument table me star+fixed mix header ke left column ko collapse karta tha
            // (letterhead text vertical ho jata tha) — dono fixed pixel rakhein.
            var headerLeft = _width - 2 * F(53) - F(420); // PagePadding (L+R) ke baad content width
            header.Columns.Add(new TableColumn { Width = new GridLength(headerLeft) });
            header.Columns.Add(new TableColumn { Width = new GridLength(F(420)) });
            var group = new TableRowGroup();
            var row = new TableRow();

            var left = new TableCell
            {
                BorderBrush = Brush(HeaderLine), BorderThickness = new Thickness(0, 0, 0, F(3)),
                Padding = new Thickness(0, 0, F(10), F(8)),
            };
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("pack://application:,,,/Assets/company-logo.png");
                bmp.EndInit();
                var logo = new Image { Source = bmp, Width = F(76), Height = F(68), Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, F(12), 0) };
                left.Blocks.Add(new Paragraph(new InlineUIContainer(logo)) { Margin = new Thickness(0) });
            }
            catch
            {
                // logo missing — header text-only (display-only rule, kuch invent nahi)
            }

            left.Blocks.Add(new Paragraph(new Run("BRIDGELINE GLOBAL LOGISTICS PVT LTD"))
            {
                FontSize = F(18), FontWeight = FontWeights.Bold, Margin = new Thickness(0),
            });

            var right = new TableCell
            {
                BorderBrush = Brush(HeaderLine), BorderThickness = new Thickness(0, 0, 0, F(3)),
                Padding = new Thickness(0, 0, 0, F(8)),
            };
            right.Blocks.Add(new Paragraph(new Run($"MONTH / YEAR: {_report.MonthLabel}"))
            {
                FontSize = F(20), FontWeight = FontWeights.Bold, Margin = new Thickness(0), TextAlignment = TextAlignment.Right,
            });
            right.Blocks.Add(new Paragraph(new Run(_split ? "FREIGHT IMPACT - MARKET VS RETAIL" : "FREIGHT IMPACT - DATE-WISE FREIGHT & DIFFERENCE"))
            {
                FontSize = F(15), FontWeight = FontWeights.Bold, Margin = new Thickness(0, F(5), 0, 0), TextAlignment = TextAlignment.Right,
            });

            row.Cells.Add(left);
            row.Cells.Add(right);
            group.Rows.Add(row);
            header.RowGroups.Add(group);
            return header;
        }

        private readonly record struct Kpi(string Label, string Value, double? Diff);

        private Table BuildKpis()
        {
            var items = new List<Kpi>();
            if (_split)
            {
                items.Add(_trips
                    ? new Kpi("TRIPS / TONNAGE (MT)", $"{_report.Trips} / {N0(_report.Tons)}", null)
                    : new Kpi("TONNAGE (MT)", N0(_report.Tons), null));
                items.Add(new Kpi("ACTUAL FREIGHT (Rs)", N0(_report.ActualAmount), null));
                items.Add(new Kpi("EXPECTED FREIGHT (Rs)", N0(_report.ExpectedAmount), null));
                items.Add(new Kpi("MARKET DIFFERENCE (Rs)", Diff(_report.MarketDifference), _report.MarketDifference));
                items.Add(new Kpi("RETAIL DIFFERENCE (Rs)", Diff(_report.RetailDifference), _report.RetailDifference));
                items.Add(new Kpi("NET DIFFERENCE (Rs)", Diff(_report.Difference), _report.Difference));
            }
            else
            {
                if (_trips) items.Add(new Kpi("TOTAL TRIPS", _report.Trips.ToString(Inv), null));
                items.Add(new Kpi("TOTAL TONNAGE (MT)", N0(_report.Tons), null));
                items.Add(new Kpi("ACTUAL FREIGHT (Rs)", N0(_report.ActualAmount), null));
                items.Add(new Kpi("EXPECTED FREIGHT (Rs)", N0(_report.ExpectedAmount), null));
                items.Add(new Kpi("TOTAL DIFFERENCE (Rs)", Diff(_report.Difference), _report.Difference));
            }

            var table = new Table { CellSpacing = F(6) };
            for (var i = 0; i < items.Count; i++)
            {
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            }

            var group = new TableRowGroup();
            var row = new TableRow();
            foreach (var item in items)
            {
                // Difference = Actual - Expected
                // Negative = Shortfall (RED), Positive = Excess (GREEN)
                var (bg, border) = item.Diff switch
                {
                    < 0 => (KpiRed, KpiRedBorder),   // Shortfall = RED
                    > 0 => (KpiGreen, KpiGreenBorder), // Excess = GREEN
                    _ => (KpiBlue, KpiBlueBorder),
                };
                var valueColor = item.Diff switch { < 0 => Red, > 0 => Green, _ => Ink };

                var cell = new TableCell
                {
                    Background = Brush(bg),
                    BorderBrush = Brush(border),
                    BorderThickness = new Thickness(0, F(3), 0, 0),
                    Padding = new Thickness(F(5)),
                    TextAlignment = TextAlignment.Center,
                };
                cell.Blocks.Add(new Paragraph(new Run(item.Label)) { FontSize = F(12.5), Margin = new Thickness(0) });
                cell.Blocks.Add(new Paragraph(new Run(item.Value))
                {
                    FontSize = F(20), FontWeight = FontWeights.Bold, Margin = new Thickness(0, F(5), 0, 0),
                    Foreground = Brush(item.Diff is null ? Ink : valueColor),
                });
                row.Cells.Add(cell);
            }

            group.Rows.Add(row);
            table.RowGroups.Add(group);
            return table;
        }

        // ------------------------------------------------------------------
        // Period summary (combined layout)
        // ------------------------------------------------------------------

        private Table BuildPeriodSummary()
        {
            var heads = _trips
                ? new[] { "DATE RANGE", "RATE / TON", "TRIPS", "TONNAGE", "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" }
                : new[] { "DATE RANGE", "RATE / TON", "TONNAGE", "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" };
            var table = new Table { CellSpacing = 0 };
            for (var i = 0; i < heads.Length; i++)
            {
                table.Columns.Add(new TableColumn());
            }

            var group = new TableRowGroup();
            var headRow = new TableRow();
            for (var i = 0; i < heads.Length; i++)
            {
                headRow.Cells.Add(Cell(heads[i], 12, i == 0 ? TextAlignment.Center : TextAlignment.Center, bold: true, fg: Colors.White, bg: ThBackground, padV: 5));
            }

            group.Rows.Add(headRow);

            // Har rate-period ki apni row — jitni baar rate change hua utni rows
            // (0-ton din = data nahi, wo period row nahi banata)
            var ordered = _report.Days.Where(d => d.Tons > 0).OrderBy(d => d.Date).ToList();
            var periods = new List<List<FreightImpactDay>>();
            foreach (var d in ordered)
            {
                if (periods.Count == 0 || Math.Abs(periods[^1][0].ActualRate - d.ActualRate) > 0.001)
                {
                    periods.Add(new List<FreightImpactDay>());
                }
                periods[^1].Add(d);
            }

            foreach (var pd in periods)
            {
                var rate = pd[0].ActualRate;
                var tons = pd.Sum(x => x.Tons);
                var actual = pd.Sum(x => x.ActualAmount);
                var expectedSum = pd.All(x => x.ExpectedAmount is null)
                    ? (double?)null
                    : pd.Sum(x => x.ExpectedAmount ?? 0);
                var diff = expectedSum is null ? (double?)null : actual - expectedSum;
                var range = $"{pd[0].Date.ToString("dd-MMM", Inv)} to {pd[^1].Date.ToString("dd-MMM", Inv)}";
                group.Rows.Add(SummaryRow(SummaryValues(
                    range,
                    rate > 0 ? N0(rate) : "—",
                    pd.Sum(x => x.Trips),
                    tons, actual, expectedSum, diff), diff, total: false));
            }

            group.Rows.Add(SummaryRow(SummaryValues(
                "MONTHLY TOTAL", "—", _report.Trips,
                _report.Tons, _report.ActualAmount, _report.ExpectedAmount, _report.Difference),
                _report.Difference, total: true));
            table.RowGroups.Add(group);
            return table;
        }

        private Table BuildPeriodSummaryMarketRetail()
        {
            var heads = _trips
                ? new[] { "DATE RANGE", "RATE / TON", "TRIPS", "TONNAGE",
                    "MARKET ACTUAL", "MARKET EXPECTED", "MKT DIFF",
                    "RETAIL ACTUAL", "RETAIL EXPECTED", "RET DIFF",
                    "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" }
                : new[] { "DATE RANGE", "RATE / TON", "TONNAGE",
                    "MARKET ACTUAL", "MARKET EXPECTED", "MKT DIFF",
                    "RETAIL ACTUAL", "RETAIL EXPECTED", "RET DIFF",
                    "ACTUAL FREIGHT", "EXPECTED FREIGHT", "DIFFERENCE" };
            var table = new Table { CellSpacing = 0 };
            for (var i = 0; i < heads.Length; i++)
            {
                table.Columns.Add(new TableColumn());
            }

            var group = new TableRowGroup();
            var headRow = new TableRow();
            for (var i = 0; i < heads.Length; i++)
            {
                headRow.Cells.Add(Cell(heads[i], 11, i == 0 ? TextAlignment.Center : TextAlignment.Center, bold: true, fg: Colors.White, bg: ThBackground, padV: 4));
            }
            group.Rows.Add(headRow);

            // Har rate-period ki apni row — jitni baar rate change hua utni rows
            var ordered = _report.Days.Where(d => d.Tons > 0).OrderBy(d => d.Date).ToList();
            var periods = new List<List<FreightImpactDay>>();
            foreach (var d in ordered)
            {
                if (periods.Count == 0 || Math.Abs(periods[^1][0].ActualRate - d.ActualRate) > 0.001)
                {
                    periods.Add(new List<FreightImpactDay>());
                }
                periods[^1].Add(d);
            }

            foreach (var pd in periods)
            {
                var rate = pd[0].ActualRate;
                var tons = pd.Sum(x => x.Tons);
                var trips = pd.Sum(x => x.Trips);
                var mktActual = pd.Sum(x => x.MarketActual ?? 0);
                var mktExpected = pd.Sum(x => x.MarketExpected ?? 0);
                var mktDiff = mktActual - mktExpected;
                var retActual = pd.Sum(x => x.RetailActual ?? 0);
                var retExpected = pd.Sum(x => x.RetailExpected ?? 0);
                var retDiff = retActual - retExpected;
                var actual = pd.Sum(x => x.ActualAmount);
                var expectedSum = pd.All(x => x.ExpectedAmount is null)
                    ? (double?)null
                    : pd.Sum(x => x.ExpectedAmount ?? 0);
                var diff = expectedSum is null ? (double?)null : actual - expectedSum;
                var range = $"{pd[0].Date.ToString("dd-MMM", Inv)} to {pd[^1].Date.ToString("dd-MMM", Inv)}";

                var values = new List<string> { range, rate > 0 ? N0(rate) : "—" };
                if (_trips) values.Add(trips.ToString(Inv));
                values.AddRange(new[]
                {
                    N0(tons),
                    N0(mktActual), N0(mktExpected), Diff(mktDiff),
                    N0(retActual), N0(retExpected), Diff(retDiff),
                    N0(actual), expectedSum is null ? "—" : N0(expectedSum.Value), diff is null ? "—" : Diff(diff.Value)
                });
                group.Rows.Add(SummaryRow(values, diff, total: false));
            }

            // Monthly total row
            var totalValues = new List<string> { "MONTHLY TOTAL", "—" };
            if (_trips) totalValues.Add(_report.Trips.ToString(Inv));
            totalValues.AddRange(new[]
            {
                N0(_report.Tons),
                N0(_report.MarketActual), N0(_report.MarketExpected), Diff(_report.MarketDifference),
                N0(_report.RetailActual), N0(_report.RetailExpected), Diff(_report.RetailDifference),
                N0(_report.ActualAmount), N0(_report.ExpectedAmount), Diff(_report.Difference)
            });
            group.Rows.Add(SummaryRow(totalValues, _report.Difference, total: true));

            table.RowGroups.Add(group);
            return table;
        }

        private List<string> SummaryValues(string first, string rate, int trips, double tons, double actual, double? expected, double? diff)
        {
            var values = new List<string> { first, rate };
            if (_trips) values.Add(trips.ToString(Inv));
            values.AddRange(new[]
            {
                N0(tons),
                N0(actual),
                expected is null ? "—" : N0(expected.Value),
                diff is null ? "—" : Diff(diff.Value),
            });
            return values;
        }

        private TableRow SummaryRow(IReadOnlyList<string> values, double? diff, bool total)
        {
            var row = new TableRow();
            for (var i = 0; i < values.Count; i++)
            {
                var isDiff = i == values.Count - 1;
                row.Cells.Add(Cell(values[i], 12.5, TextAlignment.Center,
                    bold: isDiff || total, fg: isDiff && diff is not null ? DiffColor(diff.Value) : Ink,
                    bg: total ? TotalBackground : null, padV: 5));
            }

            return row;
        }

        // ------------------------------------------------------------------
        // Combined layout: day tables 1-15 | 16-end
        // ------------------------------------------------------------------

        private Table BuildHalves()
        {
            var daysInMonth = DateTime.DaysInMonth(_report.Year, _report.Month);
            // Duplicate day-number par ToDictionary "same key" crash karta tha (06-Nov CRITICAL) —
            // GroupBy se pehli entry jeet, crash kabhi nahi.
            var byDay = _report.Days.GroupBy(d => d.Date.Day).ToDictionary(g => g.Key, g => g.First());

            // Sirf data wale din — khali din ki rows PDF me nahi (jitni entries utna print)
            var half1Has = Enumerable.Range(1, Math.Min(15, daysInMonth)).Any(byDay.ContainsKey);
            var half2Has = Enumerable.Range(16, Math.Max(0, daysInMonth - 15)).Any(byDay.ContainsKey);

            var wrap = new Table { CellSpacing = F(4) };
            var group = new TableRowGroup();
            var row = new TableRow();

            if (half1Has && half2Has)
            {
                wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                row.Cells.Add(HalfCell(1, Math.Min(15, daysInMonth), byDay));
                row.Cells.Add(HalfCell(16, daysInMonth, byDay));
            }
            else if (half1Has)
            {
                wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                row.Cells.Add(HalfCell(1, Math.Min(15, daysInMonth), byDay));
            }
            else if (half2Has)
            {
                wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                row.Cells.Add(HalfCell(16, daysInMonth, byDay));
            }
            else
            {
                wrap.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                row.Cells.Add(new TableCell { Padding = new Thickness(0) });
            }

            group.Rows.Add(row);
            wrap.RowGroups.Add(group);
            return wrap;
        }

        private TableCell HalfCell(int from, int to, Dictionary<int, FreightImpactDay> byDay)
        {
            var cell = new TableCell { Padding = new Thickness(0) };

            // Sirf data wale din (jitni entries utni rows)
            var present = Enumerable.Range(from, to - from + 1).Where(byDay.ContainsKey).ToList();
            var heading = present.Count > 0 ? $"DAYS {present[0]}–{present[present.Count - 1]}" : "DAYS";
            cell.Blocks.Add(new Paragraph(new Run(heading))
            {
                FontSize = F(19), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, F(3)), TextAlignment = TextAlignment.Center,
            });

            var headsAll = new[] { "DATE", "TRIPS", "TON", "Freight", "ACTUAL (Rs)", "EXPECTED / T", "EXPECTED (Rs)", "DIFF. (Rs)" };
            var weightsAll = new[] { 8.0, 8, 8, 10, 16, 14.5, 19, 16.5 };
            var skipTrips = _trips ? -1 : 1; // TRIPS index 1 — toggle off par hata do
            var heads = headsAll.Where((_, i) => i != skipTrips).ToArray();
            var weights = weightsAll.Where((_, i) => i != skipTrips).ToArray();

            var table = new Table { CellSpacing = 0 };
            foreach (var w in weights)
            {
                table.Columns.Add(new TableColumn { Width = new GridLength(w, GridUnitType.Star) });
            }

            var rows = new TableRowGroup();
            var headRow = new TableRow();
            for (var i = 0; i < heads.Length; i++)
            {
                headRow.Cells.Add(Cell(heads[i], 11.5, i == 0 ? TextAlignment.Center : TextAlignment.Center, bold: true, fg: Colors.White, bg: ThBackground, padV: 6));
            }

            rows.Rows.Add(headRow);

            foreach (var day in present)
            {
                var zebra = present.IndexOf(day) % 2 == 1 ? EvenRow : (Color?)null;
                var r = new TableRow();
                byDay.TryGetValue(day, out var d);

                r.Cells.Add(Cell(day.ToString(Inv), 12, TextAlignment.Center, bold: true, fg: DateBlue, bg: zebra));
                if (_trips) r.Cells.Add(Cell(d.Trips.ToString(Inv), 12, TextAlignment.Center, bg: zebra));
                r.Cells.Add(Cell(N0(d.Tons), 12, TextAlignment.Center, bg: zebra));
                r.Cells.Add(Cell(N0(d.ActualRate), 12, TextAlignment.Center, bg: zebra));
                r.Cells.Add(Cell(N0(d.ActualAmount), 12, TextAlignment.Center, bg: zebra));
                r.Cells.Add(RateCell(d.ExpectedRate, d.ActualRate, zebra));
                r.Cells.Add(Cell(d.ExpectedAmount is double ea ? N0(ea) : "—", 12, TextAlignment.Center, bg: zebra));
                r.Cells.Add(DiffCell(d.Difference, zebra));
                rows.Rows.Add(r);
            }

            table.RowGroups.Add(rows);
            cell.Blocks.Add(table);
            return cell;
        }

        // ------------------------------------------------------------------
        // Split layout: Market | Retail | Combined, ek table
        // ------------------------------------------------------------------

        private Table BuildSplitTable()
        {
            var daysInMonth = DateTime.DaysInMonth(_report.Year, _report.Month);
            // Duplicate day-number par ToDictionary "same key" crash karta tha (06-Nov CRITICAL) —
            // GroupBy se pehli entry jeet, crash kabhi nahi.
            var byDay = _report.Days.GroupBy(d => d.Date.Day).ToDictionary(g => g.Key, g => g.First());

            // DATE, (TRIPS), TON, HSD | (ACTUAL, EXPECTED/T, EXPECTED, DIFF) x 3
            var baseCols = _trips ? new List<double> { 4.2, 4.2, 4.6 } : new List<double> { 4.2, 4.6 };
            var weights = new List<double>(baseCols);
            for (var g = 0; g < 3; g++)
            {
                weights.AddRange(new[] { 7.6, 6.4, 7.6, 6.2 });
            }

            var table = new Table { CellSpacing = 0 };
            foreach (var w in weights)
            {
                table.Columns.Add(new TableColumn { Width = new GridLength(w, GridUnitType.Star) });
            }

            var rows = new TableRowGroup();

            var leadSpan = _trips ? 3 : 2;
            var groupRow = new TableRow();
            groupRow.Cells.Add(Cell(string.Empty, 11, TextAlignment.Center, bold: true, fg: Colors.White, bg: Ink, span: leadSpan, padV: 3.5));
            groupRow.Cells.Add(Cell("MARKET FREIGHT", 12, TextAlignment.Center, bold: true, fg: Colors.White, bg: ThBackground, span: 4, padV: 3.5));
            groupRow.Cells.Add(Cell("RETAIL FREIGHT", 12, TextAlignment.Center, bold: true, fg: Colors.White, bg: Amber, span: 4, padV: 3.5));
            groupRow.Cells.Add(Cell("COMBINED", 12, TextAlignment.Center, bold: true, fg: Colors.White, bg: Ink, span: 4, padV: 3.5));
            rows.Rows.Add(groupRow);

            var headsAll = new List<string> { "DATE", "TRIPS", "TON" };
            if (!_trips) headsAll.RemoveAt(1);
            var heads = headsAll
                .Concat(Enumerable.Repeat(new[] { "ACTUAL (Rs)", "EXPECTED / T", "EXPECTED (Rs)", "DIFF. (Rs)" }, 3).SelectMany(x => x))
                .ToArray();
            var headRow = new TableRow();
            for (var i = 0; i < heads.Length; i++)
            {
                var lead = _trips ? 3 : 2;
                var bg = i < lead ? Ink : i < lead + 4 ? ThBackground : i < lead + 8 ? Amber : Ink;
                headRow.Cells.Add(Cell(heads[i], 10.5, i == 0 ? TextAlignment.Center : TextAlignment.Center, bold: true, fg: Colors.White, bg: bg, padV: 4));
            }

            rows.Rows.Add(headRow);

            foreach (var day in byDay.Keys.OrderBy(k => k))
            {
                var zebra = day % 2 == 0 ? EvenRow : (Color?)null;
                var r = new TableRow();
                byDay.TryGetValue(day, out var d);
                r.Cells.Add(Cell(day.ToString(Inv), 11.5, TextAlignment.Center, bold: true, fg: DateBlue, bg: zebra, padV: 3.2));

                if (_trips) r.Cells.Add(Cell(d.Trips.ToString(Inv), 11, TextAlignment.Center, bg: zebra, padV: 3.2));
                r.Cells.Add(Cell(N0(d.Tons), 11, TextAlignment.Center, bg: zebra, padV: 3.2));

                AddComponent(r, d.MarketActual, d.MarketRate, _settings.MarketRate, d.MarketExpected, d.MarketDifference, zebra);
                AddComponent(r, d.RetailActual, d.RetailRate, _settings.RetailRate, d.RetailExpected, d.RetailDifference, zebra);
                AddComponent(r, d.ActualAmount, d.ExpectedRate, d.ActualRate, d.ExpectedAmount, d.Difference, zebra);
                rows.Rows.Add(r);
            }

            var total = new TableRow();
            total.Cells.Add(Cell("TOTAL", 11.5, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            if (_trips) total.Cells.Add(Cell(_report.Trips.ToString(Inv), 11, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            total.Cells.Add(Cell(N0(_report.Tons), 11, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            AddTotal(total, _report.MarketActual, _report.MarketExpected, _report.MarketDifference);
            AddTotal(total, _report.RetailActual, _report.RetailExpected, _report.RetailDifference);
            AddTotal(total, _report.ActualAmount, _report.ExpectedAmount, _report.Difference);
            rows.Rows.Add(total);

            table.RowGroups.Add(rows);
            return table;
        }

        private void AddComponent(TableRow row, double? actual, double? rate, double actualRate, double? expected, double? diff, Color? zebra)
        {
            row.Cells.Add(Cell(actual is double a ? N0(a) : "—", 11, TextAlignment.Center, bg: zebra, padV: 3.2));
            row.Cells.Add(RateCell(rate, actualRate, zebra, size: 11, padV: 3.2));
            row.Cells.Add(Cell(expected is double e ? N0(e) : "—", 11, TextAlignment.Center, bg: zebra, padV: 3.2));
            row.Cells.Add(DiffCell(diff, zebra, size: 11, padV: 3.2));
        }

        private void AddTotal(TableRow row, double actual, double expected, double diff)
        {
            // Weighted average expected rate — sirf un dinon ke tons par jin ka HSD rate maujood hai.
            var pricedTons = _report.Days.Where(d => d.ExpectedAmount is not null).Sum(d => d.Tons);
            var avgRate = pricedTons > 0 ? (expected / pricedTons).ToString("N2", Inv) : string.Empty;

            row.Cells.Add(Cell(N0(actual), 11, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            row.Cells.Add(Cell(avgRate, 11, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            row.Cells.Add(Cell(N0(expected), 11, TextAlignment.Center, bold: true, bg: TotalBackground, padV: 4));
            row.Cells.Add(Cell(Diff(diff), 11, TextAlignment.Center, bold: true, fg: DiffColor(diff), bg: TotalBackground, padV: 4));
        }

        // ------------------------------------------------------------------
        // Cells + formats
        // ------------------------------------------------------------------

        private TableCell Cell(string text, double size, TextAlignment align, bool bold = false, Color? fg = null, Color? bg = null, int span = 1, double padV = 3)
        {
            var cell = new TableCell(new Paragraph(new Run(text)) { Margin = new Thickness(0) })
            {
                FontSize = F(size),
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextAlignment = align,
                Padding = new Thickness(F(9), F(padV), F(9), F(padV)),
                BorderBrush = Brush(CellBorder),
                BorderThickness = new Thickness(1),
                ColumnSpan = span,
            };
            if (fg is Color f) cell.Foreground = Brush(f);
            if (bg is Color b) cell.Background = Brush(b);
            return cell;
        }

        /// <summary>Expected / T: actual se upar = laal box, neeche = hara box, barabar = koi rang nahi.</summary>
        private TableCell RateCell(double? expectedRate, double actualRate, Color? zebra, double size = 12, double padV = 6)
        {
            if (expectedRate is not double rate)
            {
                return Cell("—", size, TextAlignment.Center, bg: zebra, padV: padV);
            }

            var text = rate.ToString("N2", Inv);
            if (rate > actualRate + 0.005)
            {
                return Cell(text, size, TextAlignment.Center, bold: true, fg: RateRedText, bg: RateRedBox, padV: padV);
            }

            if (rate < actualRate - 0.005)
            {
                return Cell(text, size, TextAlignment.Center, bold: true, fg: Green, bg: RateGreenBox, padV: padV);
            }

            return Cell(text, size, TextAlignment.Center, bg: zebra, padV: padV);
        }

        private TableCell DiffCell(double? diff, Color? zebra, double size = 12, double padV = 6)
        {
            if (diff is not double value)
            {
                return Cell("—", size, TextAlignment.Center, bg: zebra, padV: padV);
            }

            return Cell(Diff(value), size, TextAlignment.Center, bold: Math.Round(value) != 0, fg: DiffColor(value), bg: zebra, padV: padV);
        }

        private static Color DiffColor(double value)
        {
            var rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
            return rounded < 0 ? Red : rounded > 0 ? Green : Ink;
        }

        private static string N0(double value) =>
            Math.Round(value, 0, MidpointRounding.AwayFromZero).ToString("N0", Inv);

        private static string Diff(double value)
        {
            var rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
            if (rounded == 0) return "0";
            return (rounded < 0 ? "-" : string.Empty) + Math.Abs(rounded).ToString("N0", Inv);
        }
    }
}
