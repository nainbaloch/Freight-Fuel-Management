using System.IO;
using System.Globalization;
using BGLFreightFuel.Models;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using ClosedXML.Excel;

namespace BGLFreightFuel.Services.FreightImpact;

public interface IFreightImpactService
{
    /// <summary>Master Excel (Truck #, Qty, TLA DateTime, Freight) read-only padhta hai — file ko kabhi change nahi karta.</summary>
    FreightImpactImport ReadWorkbook(string path);

    /// <summary>Import me jo mahine hain (date order).</summary>
    IReadOnlyList<FreightImpactMonth> GetMonths(FreightImpactImport import);

    /// <summary>Ek mahine ki report — expected freight approved engine + database ke daily HSD rates se.</summary>
    FreightImpactReport Build(FreightImpactImport import, int year, int month);
}

/// <summary>
/// Freight Impact — Excel ke trips ko daily HSD rate par approved BGL engine (IFreightCalculator,
/// 50% pass-through) se compare karta hai. Calculation yahan dobara nahi likhi gayi: Daily Impact wala
/// hi engine aur DailyImpactReader (HSD periods + carry-forward) use hota hai, taake dono menus ke numbers match karein.
/// </summary>
public class FreightImpactService : IFreightImpactService
{
    private static readonly string[] DateFormats =
    {
        "dd/MM/yy", "d/M/yy", "dd/MM/yyyy", "d/M/yyyy",
        "dd-MM-yy", "d-M-yy", "dd-MM-yyyy", "d-M-yyyy",
        "dd-MMM-yy", "dd-MMM-yyyy", "d-MMM-yy", "d-MMM-yyyy",
        "yyyy-MM-dd", "yyyy/MM/dd",
        "dd/MM/yy HH:mm", "dd/MM/yy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss",
        "d/M/yyyy H:mm", "d/M/yyyy H:mm:ss", "d/M/yy H:mm", "d/M/yy H:mm:ss",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss",
    };

    private readonly IDailyImpactReader _daily;
    private readonly IFreightCalculator _calculator;
    private readonly IDatabaseService _database;

    public FreightImpactService(IDailyImpactReader daily, IFreightCalculator calculator, IDatabaseService database)
    {
        _daily = daily;
        _calculator = calculator;
        _database = database;
    }

    /// <summary>Us date par lagoo implemented freight rate (freight_rates ka era total) —
    /// reference PDF jaisa: actual = Ton x era rate (3,564/3,623/3,703 periods).</summary>
    private double EraRate(DateOnly date)
    {
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT total_freight FROM freight_rates WHERE deleted_at IS NULL AND total_freight IS NOT NULL AND effective_date <= @d ORDER BY effective_date DESC LIMIT 1";
        cmd.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var v = cmd.ExecuteScalar();
        return v is not null and not DBNull ? Convert.ToDouble(v) : 0;
    }

    // =====================================================================
    // Excel import
    // =====================================================================

    public FreightImpactImport ReadWorkbook(string path)
    {
        var fileName = Path.GetFileName(path);
        try
        {
            // FileShare.ReadWrite: Excel me khuli file bhi padhi ja sake. File ko kabhi write nahi karte.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var workbook = new XLWorkbook(stream);

            foreach (var sheet in workbook.Worksheets)
            {
                if (TryFindHeader(sheet, out var header))
                {
                    return ReadSheet(sheet, header, fileName);
                }
            }

            return Fail(fileName, "Excel me Truck #, Qty, TLA DateTime (ya Date) aur Freight columns nahi mile.");
        }
        catch (Exception ex)
        {
            return Fail(fileName, "Excel file nahi khuli: " + ex.Message);
        }
    }

    private static FreightImpactImport Fail(string fileName, string error) =>
        new() { FileName = fileName, Error = error };

    private readonly record struct HeaderMap(int Row, int Truck, int Qty, int Date, int Freight);

    private static bool TryFindHeader(IXLWorksheet sheet, out HeaderMap header)
    {
        header = default;
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastCol = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow == 0 || lastCol == 0)
        {
            return false;
        }

        for (var r = 1; r <= Math.Min(20, lastRow); r++)
        {
            int truck = 0, qty = 0, date = 0, freight = 0;
            for (var c = 1; c <= Math.Min(40, lastCol); c++)
            {
                var key = Normalize(sheet.Cell(r, c).GetString());
                if (key.Length == 0) continue;

                if (truck == 0 && key is "truck" or "truckno" or "vehicle" or "vehicleno" or "truckno.")
                    truck = c;
                else if (qty == 0 && key is "qty" or "quantity" or "ton" or "tons" or "tonnage" or "mt")
                    qty = c;
                else if (date == 0 && key is "tladatetime" or "tladate" or "date" or "datetime" or "tla")
                    date = c;
                else if (freight == 0 && key is "freight" or "freightrate" or "rate")
                    freight = c;
            }

            // Format (user-approved): Qty (Ton) + Date ZAROORI. Truck # optional.
            // Freight column ho to per-row actual usi se (lazmi), warna era rate se (DB).
            if (qty > 0 && date > 0 && (truck > 0 || freight > 0))
            {
                header = new HeaderMap(r, truck, qty, date, freight);
                return true;
            }
        }

        return false;
    }

    private static string Normalize(string text) =>
        text.Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("#", string.Empty);

    private static FreightImpactImport ReadSheet(IXLWorksheet sheet, HeaderMap h, string fileName)
    {
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? h.Row;
        var rows = new List<FreightTripRow>();
        var seen = new HashSet<string>();
        var skippedRows = new List<int>();
        int read = 0, zeroQty = 0, duplicates = 0;

        for (var r = h.Row + 1; r <= lastRow; r++)
        {
            var cTruck = sheet.Cell(r, h.Truck);
            var cQty = sheet.Cell(r, h.Qty);
            var cDate = sheet.Cell(r, h.Date);
            var cFreight = h.Freight > 0 ? sheet.Cell(r, h.Freight) : null;

            if (cTruck.IsEmpty() && cQty.IsEmpty() && cDate.IsEmpty() && (cFreight is null || cFreight.IsEmpty()))
            {
                continue; // bilkul khali row — count nahi hoti
            }

            read++;
            var truck = cTruck.GetString().Trim();
            if (truck.Length == 0) truck = "Trip-" + r.ToString(CultureInfo.InvariantCulture); // Truck # optional
            double freightVal = 0;
            var hasFreight = cFreight is not null && TryNumber(cFreight, out freightVal) && freightVal > 0;
            if (!TryNumber(cQty, out var qty) || qty < 0
                || !TryDate(cDate, out var date)
                || (cFreight is not null && !hasFreight)) // Freight column ho to har row me lazmi
            {
                skippedRows.Add(r);
                continue;
            }

            if (qty == 0) zeroQty++;

            var freight = hasFreight ? freightVal : 0; // 0 = era rate se compute hoga (Build me)
            var key = string.Create(CultureInfo.InvariantCulture, $"{truck.ToUpperInvariant()}|{qty}|{date:yyyyMMdd}|{freight}");
            if (!seen.Add(key)) duplicates++;

            rows.Add(new FreightTripRow { Truck = truck, Qty = qty, Date = date, Freight = freight, SourceRow = r });
        }

        var warnings = new List<string>();
        if (skippedRows.Count > 0)
        {
            var sample = string.Join(", ", skippedRows.Take(8));
            warnings.Add($"{skippedRows.Count} row(s) skip hui (truck / qty / date / freight galat ya khali) — Excel rows: {sample}" +
                         (skippedRows.Count > 8 ? " ..." : string.Empty));
        }

        if (zeroQty > 0)
        {
            warnings.Add($"{zeroQty} row(s) me Qty = 0 hai — ye include hain (trip count me aati hain), Excel me check kar lein.");
        }

        if (duplicates > 0)
        {
            warnings.Add($"{duplicates} row(s) pichli kisi row jaisi bilkul same hain (truck, qty, date, freight) — remove nahi ki gayi; " +
                         "agar ye double entry hain to tonnage zyada aayegi.");
        }

        return new FreightImpactImport
        {
            FileName = fileName,
            Rows = rows,
            RowsRead = read,
            RowsSkipped = skippedRows.Count,
            ZeroQtyRows = zeroQty,
            DuplicateLookingRows = duplicates,
            Warnings = warnings,
            Error = rows.Count == 0 ? "Excel me ek bhi valid trip row nahi mili." : null,
        };
    }

    private static bool TryNumber(IXLCell cell, out double value)
    {
        value = 0;
        if (cell.IsEmpty()) return false;
        if (cell.DataType == XLDataType.Number)
        {
            value = cell.GetDouble();
            return double.IsFinite(value);
        }

        var text = cell.GetString().Trim().Replace(",", string.Empty);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static bool TryDate(IXLCell cell, out DateOnly date)
    {
        date = default;
        if (cell.IsEmpty()) return false;

        if (cell.DataType == XLDataType.DateTime)
        {
            date = DateOnly.FromDateTime(cell.GetDateTime());
            return true;
        }

        if (cell.DataType == XLDataType.Number)
        {
            try
            {
                date = DateOnly.FromDateTime(DateTime.FromOADate(cell.GetDouble()));
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        var text = cell.GetString().Trim();
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = DateOnly.FromDateTime(parsed);
            return true;
        }

        return false;
    }

    // =====================================================================
    // Months + report
    // =====================================================================

    public IReadOnlyList<FreightImpactMonth> GetMonths(FreightImpactImport import) =>
        import.Rows
            .GroupBy(r => (r.Date.Year, r.Date.Month))
            .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g => new FreightImpactMonth { Year = g.Key.Year, Month = g.Key.Month, RowCount = g.Count() })
            .ToList();

    public FreightImpactReport Build(FreightImpactImport import, int year, int month)
    {
        // Poori HSD history (windowDays = max): carry-forward semantics DailyImpactReader ke hi hain.
        var daily = _daily.Read(int.MaxValue);
        var byDate = new Dictionary<DateOnly, double>();
        foreach (var row in daily.Rows)
        {
            byDate[row.Date] = row.DieselRate;
        }

        return Build(import, year, month, d => byDate.TryGetValue(d, out var rate) ? rate : null);
    }

    /// <summary>Testable core — hsdLookup har din ka effective HSD deta hai (null = rate maujood nahi).</summary>
    internal FreightImpactReport Build(FreightImpactImport import, int year, int month, Func<DateOnly, double?> hsdLookup)
    {
        var settings = CalculationSettings.ApprovedDefaults;
        var monthRows = import.Rows.Where(r => r.Date.Year == year && r.Date.Month == month).ToList();

        // Market/Retail actual alag tabhi nikalta hai jab Excel ka Freight approved current total (3,703) hi ho —
        // warna split invent karna padta, jo hum nahi karte.
        var split = monthRows.Count > 0
            && monthRows.All(r => r.Freight > 0)
            && Math.Abs(settings.MarketRate + settings.RetailRate - settings.CurrentTotal) < 0.005
            && monthRows.All(r => Math.Abs(r.Freight - settings.CurrentTotal) < 0.005);

        var days = new List<FreightImpactDay>();
        foreach (var group in monthRows.GroupBy(r => r.Date).OrderBy(g => g.Key))
        {
            var trips = group.Select(r => r.Truck.Trim().ToUpperInvariant()).Distinct().Count();
            var tons = group.Sum(r => r.Qty);
            var actual = group.Sum(r => r.Qty * (r.Freight > 0 ? r.Freight : EraRate(r.Date)));

            var hsd = hsdLookup(group.Key);
            double? marketRate = null, retailRate = null, marketExpected = null, retailExpected = null;
            if (hsd is double h && h > 0)
            {
                var calc = _calculator.CalculateRecommendation(h, settings);
                marketRate = calc.CalculatedMarketExact;
                retailRate = calc.CalculatedRetailExact;
                marketExpected = RoundRupee(tons * calc.CalculatedMarketExact);
                retailExpected = RoundRupee(tons * calc.CalculatedRetailExact);
            }

            days.Add(new FreightImpactDay
            {
                Date = group.Key,
                Trips = trips,
                Tons = tons,
                ActualAmount = actual,
                Hsd = hsd,
                MarketRate = marketRate,
                RetailRate = retailRate,
                MarketExpected = marketExpected,
                RetailExpected = retailExpected,
                MarketActual = split ? tons * settings.MarketRate : null,
                RetailActual = split ? tons * settings.RetailRate : null,
            });
        }

        return new FreightImpactReport { Year = year, Month = month, Days = days, SplitAvailable = split };
    }

    private static double RoundRupee(double value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
