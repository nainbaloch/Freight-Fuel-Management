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

    /// <summary>Manual rozana entry save (upsert by date — ek date = ek entry).</summary>
    void SaveDayEntry(DateOnly date, double tons, int? trips);

    /// <summary>Existing entry ko id se update karo (date bhi badal sakti hai).</summary>
    void UpdateDayEntry(long id, DateOnly date, double tons, int? trips);

    /// <summary>Manual entry soft-delete.</summary>
    void DeleteDayEntry(long id);

    /// <summary>Saavi manual entries (date DESC).</summary>
    List<FreightImpactSavedEntry> GetSavedEntries();

    /// <summary>Manual entries jin mahino me hain (Excel se azad — bina import ke bhi month dropdown bharta hai).</summary>
    IReadOnlyList<FreightImpactMonth> GetSavedMonths();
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

    /// <summary>Us date par lagoo freight period (total + recorded market component).</summary>
    private (double Total, double? Market) CoveringPeriod(DateOnly date)
    {
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT total_freight, new_market FROM freight_rates WHERE deleted_at IS NULL AND total_freight IS NOT NULL AND effective_date <= @d ORDER BY effective_date DESC LIMIT 1";
        cmd.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (0, null);
        var total = Convert.ToDouble(r.GetValue(0));
        double? market = r.IsDBNull(1) ? null : Convert.ToDouble(r.GetValue(1));
        return (total, market);
    }

    /// <summary>
    /// Actual ko Market/Retail me split — SIRF jab din ka actual rate recorded period
    /// total ke barabar ho (Market + Retail = Total, DB history se deterministic).
    /// Warna breakdown unknown hai — (null, null) = split view me "—".
    /// </summary>
    private (double? Market, double? Retail) ActualSplit(DateOnly date, double tons, double dayRate)
    {
        var (total, market) = CoveringPeriod(date);
        if (tons <= 0) return (null, null);

        // DB history me recorded market component ho to wo (deterministic)
        if (total > 0 && market is double m && Math.Abs(dayRate - total) <= 0.001)
        {
            return (tons * m, tons * (total - m));
        }

        // Fallback: approved current split (Market 3,128 + Retail 575 = 3,703)
        var st = CalculationSettings.ApprovedDefaults;
        if (Math.Abs(dayRate - st.CurrentTotal) <= 0.001)
        {
            return (tons * st.MarketRate, tons * st.RetailRate);
        }

        return (null, null);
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

            return Fail(fileName, "Could not find Truck #, Qty, TLA DateTime (or Date) and Freight columns in the Excel file.");
        }
        catch (Exception ex)
        {
            return Fail(fileName, "Could not open the Excel file: " + ex.Message);
        }
    }

    private static FreightImpactImport Fail(string fileName, string error) =>
        new() { FileName = fileName, Error = error };

    public void SaveDayEntry(DateOnly date, double tons, int? trips)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();

        // Upsert by date (unique index) — same date par dobara save = update
        using (var chk = conn.CreateCommand())
        {
            chk.Transaction = tx;
            chk.CommandText = "SELECT id FROM freight_impact_days WHERE deleted_at IS NULL AND entry_date = @d";
            chk.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var result = chk.ExecuteScalar();

            if (result is long id)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE freight_impact_days SET tons = @t, trips = @tr, updated_at = @now, version = version + 1 WHERE id = @id";
                upd.Parameters.AddWithValue("@t", tons);
                upd.Parameters.AddWithValue("@tr", trips.HasValue ? trips.Value : DBNull.Value);
                upd.Parameters.AddWithValue("@now", now);
                upd.Parameters.AddWithValue("@id", id);
                upd.ExecuteNonQuery();
                tx.Commit();
                return;
            }
        }

        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO freight_impact_days (entry_date, tons, trips, created_at, updated_at) VALUES (@d, @t, @tr, @now, @now)";
            ins.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            ins.Parameters.AddWithValue("@t", tons);
            ins.Parameters.AddWithValue("@tr", trips.HasValue ? trips.Value : DBNull.Value);
            ins.Parameters.AddWithValue("@now", now);
            ins.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public void UpdateDayEntry(long id, DateOnly date, double tons, int? trips)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();

        // Doosri entry isi date par ho to date shift reject (khamoshi se merge nahi karte)
        using (var chk = conn.CreateCommand())
        {
            chk.CommandText = "SELECT id FROM freight_impact_days WHERE deleted_at IS NULL AND entry_date = @d";
            chk.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (chk.ExecuteScalar() is long other && other != id)
            {
                throw new InvalidOperationException("An entry already exists for this date — delete it first or choose another date.");
            }
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE freight_impact_days SET entry_date = @d, tons = @t, trips = @tr, updated_at = @now, version = version + 1 WHERE id = @id";
        cmd.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@t", tons);
        cmd.Parameters.AddWithValue("@tr", trips.HasValue ? trips.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void DeleteDayEntry(long id)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE freight_impact_days SET deleted_at = @now, updated_at = @now, version = version + 1 WHERE id = @id";
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public List<FreightImpactSavedEntry> GetSavedEntries()
    {
        var list = new List<FreightImpactSavedEntry>();
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, entry_date, tons, trips FROM freight_impact_days WHERE deleted_at IS NULL ORDER BY entry_date DESC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new FreightImpactSavedEntry
            {
                Id = (long)r.GetValue(0),
                Date = DateOnly.Parse(r.GetValue(1).ToString() ?? ""),
                Tons = Convert.ToDouble(r.GetValue(2)),
                Trips = r.IsDBNull(3) ? null : Convert.ToInt32(r.GetValue(3)),
            });
        }
        return list;
    }

    public IReadOnlyList<FreightImpactMonth> GetSavedMonths() =>
        GetSavedEntries()
            .GroupBy(e => (e.Date.Year, e.Date.Month))
            .OrderBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2)
            .Select(g => new FreightImpactMonth { Year = g.Key.Item1, Month = g.Key.Item2, RowCount = g.Count() })
            .ToList();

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
            warnings.Add($"{skippedRows.Count} row(s) skipped (truck / qty / date / freight invalid or empty) — Excel rows: {sample}" +
                         (skippedRows.Count > 8 ? " ..." : string.Empty));
        }

        if (zeroQty > 0)
        {
            warnings.Add($"{zeroQty} row(s) have Qty = 0 — these are included (they count in trip totals); please verify in Excel.");
        }

        if (duplicates > 0)
        {
            warnings.Add($"{duplicates} row(s) are exact duplicates of an earlier row (truck, qty, date, freight) — not removed; " +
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
            Error = rows.Count == 0 ? "No valid trip row found in the Excel file." : null,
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

        var saved = GetSavedEntries();
        return Build(import, year, month, d => byDate.TryGetValue(d, out var rate) ? rate : null, saved);
    }

    /// <summary>Testable core — hsdLookup har din ka effective HSD deta hai (null = rate maujood nahi).</summary>
    internal FreightImpactReport Build(FreightImpactImport import, int year, int month, Func<DateOnly, double?> hsdLookup)
    {
        return Build(import, year, month, hsdLookup, GetSavedEntries());
    }

    internal FreightImpactReport Build(FreightImpactImport import, int year, int month, Func<DateOnly, double?> hsdLookup, List<FreightImpactSavedEntry> savedEntries)
    {
        var settings = CalculationSettings.ApprovedDefaults;
        var monthRows = import.Rows.Where(r => r.Date.Year == year && r.Date.Month == month).ToList();

        // Market/Retail actual alag tabhi nikalta hai jab Excel ka Freight approved current total (3,703) hi ho —
        // warna split invent karna padta, jo hum nahi karte.
        // Manual entries: actual alag nahi hota, lekin EXPECTED (Market+Retail) engine se banta hai —
        // split preview allowed (actual columns "—" dikhate hain).
        var settingsSplitOk = Math.Abs(settings.MarketRate + settings.RetailRate - settings.CurrentTotal) < 0.005;
        var excelSplitOk = monthRows.Count > 0
            && monthRows.All(r => r.Freight > 0)
            && monthRows.All(r => Math.Abs(r.Freight - settings.CurrentTotal) < 0.005);
        var manualSplitOk = savedEntries.Any(sv =>
        {
            var h = hsdLookup(sv.Date);
            return h is double hv && hv > 0;
        });
        var split = settingsSplitOk && (excelSplitOk || manualSplitOk);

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

            var dayRate = tons > 0 ? actual / tons : 0;
            var (mActX, rActX) = ActualSplit(group.Key, tons, dayRate);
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
                MarketActual = mActX,
                RetailActual = rActX,
            });
        }

        // Manual rozana entries (DB) — jin dates par Excel ka data nahi hai wo add karo
        // (Excel wali dates par Excel jeet — double count nahi hota)
        var excelDates = new HashSet<DateOnly>(days.Select(d => d.Date));
        // SIRF isi mahine ki entries — doosre mahino ki entries is report me nahi
        // (warna same day-number duplicate ho kar ToDictionary crash karta tha)
        foreach (var sv in savedEntries
                     .Where(e => e.Date.Year == year && e.Date.Month == month)
                     .OrderByDescending(e => e.Date))
        {
            if (excelDates.Contains(sv.Date)) continue;
            var era = EraRate(sv.Date);
            var tonsSv = sv.Tons;
            var (mktAct, retAct) = ActualSplit(sv.Date, tonsSv, era);
            var applicable = era > 0 ? era : (double?)null;
            double? mkt = null, ret = null, mktExp = null, retExp = null;
            var hsd = hsdLookup(sv.Date);
            if (hsd is double h && h > 0)
            {
                var calc = _calculator.CalculateRecommendation(h, settings);
                mkt = calc.CalculatedMarketExact;
                ret = calc.CalculatedRetailExact;
                mktExp = RoundRupee(tonsSv * calc.CalculatedMarketExact);
                retExp = RoundRupee(tonsSv * calc.CalculatedRetailExact);
            }

            days.Add(new FreightImpactDay
            {
                Date = sv.Date,
                Trips = sv.Trips ?? 1,
                Tons = tonsSv,
                ActualAmount = tonsSv * (era > 0 ? era : 0),
                Hsd = hsd,
                MarketRate = mkt,
                RetailRate = ret,
                MarketExpected = mktExp,
                RetailExpected = retExp,
                MarketActual = mktAct,
                RetailActual = retAct,
                ApplicableRate = applicable,
            });
        }

        // Zero-ton din bhi report me (user directive 2026-11-22: tonnage OPTIONAL — din auto dikhe
        // jab tak us mahine ka HSD rate DB me hai, e.g. Nov 07→21 bina tonnage ke; 22-Nov jaise
        // future din jin ka rate PSO ne publish nahi kiya wo nahi aate). Totals untouched:
        // Tons/Trips/Amounts sab 0 — Period Summary ye din khud filter karta hai (Tons > 0).
        var monthEnd = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var lastHsd = (DateOnly?)null;
        for (var d = new DateOnly(year, month, 1); d <= monthEnd; d = d.AddDays(1))
        {
            if (hsdLookup(d) is double v && v > 0) lastHsd = d;
        }

        if (lastHsd is DateOnly padEnd)
        {
            var present = new HashSet<DateOnly>(days.Select(d => d.Date));
            for (var d = new DateOnly(year, month, 1); d <= padEnd; d = d.AddDays(1))
            {
                if (present.Contains(d)) continue;
                var hsd = hsdLookup(d);
                var era = EraRate(d);
                double? mkt = null, ret = null, mktExp = null, retExp = null;
                if (hsd is double h && h > 0)
                {
                    var calc = _calculator.CalculateRecommendation(h, settings);
                    mkt = calc.CalculatedMarketExact;
                    ret = calc.CalculatedRetailExact;
                    mktExp = 0;
                    retExp = 0;
                }

                days.Add(new FreightImpactDay
                {
                    Date = d,
                    Trips = 0,
                    Tons = 0,
                    ActualAmount = 0,
                    Hsd = hsd,
                    MarketRate = mkt,
                    RetailRate = ret,
                    MarketExpected = mktExp,
                    RetailExpected = retExp,
                    MarketActual = null,
                    RetailActual = null,
                    ApplicableRate = era > 0 ? era : null,
                });
            }
        }

        days = days.OrderBy(d => d.Date).ToList();

        return new FreightImpactReport { Year = year, Month = month, Days = days, SplitAvailable = split };
    }

    private static double RoundRupee(double value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
