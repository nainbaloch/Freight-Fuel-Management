using System.Globalization;

namespace BGLFreightFuel.Models;

/// <summary>Excel ki ek row: Truck #, Qty, TLA DateTime, Freight.</summary>
public sealed class FreightTripRow
{
    public required string Truck { get; init; }

    /// <summary>Tonnage (Qty column).</summary>
    public required double Qty { get; init; }

    public required DateOnly Date { get; init; }

    /// <summary>Freight per ton (Freight column).</summary>
    public required double Freight { get; init; }

    /// <summary>Excel sheet ki row number — import notes me traceability ke liye.</summary>
    public int SourceRow { get; init; }
}

/// <summary>Import ke baad dropdown me dikhne wala mahina.</summary>
public sealed class FreightImpactMonth
{
    public int Year { get; init; }

    public int Month { get; init; }

    public int RowCount { get; init; }

    public string Label =>
        new DateOnly(Year, Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// Excel file ka padha hua data + data-quality checks. Koi row chupchap hataai ya badli nahi jaati:
/// jo rows invalid hain wo SKIPPED count hoti hain aur note me dikhai jaati hain.
/// </summary>
public sealed class FreightImpactImport
{
    public string FileName { get; init; } = string.Empty;

    public IReadOnlyList<FreightTripRow> Rows { get; init; } = Array.Empty<FreightTripRow>();

    /// <summary>Non-empty data rows jo examine hui.</summary>
    public int RowsRead { get; init; }

    /// <summary>Invalid truck / qty / date / freight ki wajah se skip hui rows.</summary>
    public int RowsSkipped { get; init; }

    /// <summary>Qty = 0 wali rows (include hain, trip count me bhi aati hain — user ko flag karti hain).</summary>
    public int ZeroQtyRows { get; init; }

    /// <summary>Pichli kisi row jaisi bilkul same (truck, qty, date, freight) rows — flag only, remove nahi.</summary>
    public int DuplicateLookingRows { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public string? Error { get; init; }

    public bool Success => Error is null && Rows.Count > 0;
}

/// <summary>Ek din ka Freight Impact — actual freight (Excel se) vs expected freight (BGL 50% formula, engine se).</summary>
public sealed class FreightImpactDay
{
    public DateOnly Date { get; init; }

    /// <summary>Us din ke alag alag trucks (ek truck ek din = ek trip).</summary>
    public int Trips { get; init; }

    public double Tons { get; init; }

    /// <summary>Sum of Qty x Freight (Excel ke apne Freight column se).</summary>
    public double ActualAmount { get; init; }

    /// <summary>Us din ka effective HSD rate (database se) — null = us din ka rate database me nahi.</summary>
    public double? Hsd { get; init; }

    /// <summary>Market freight per ton (full precision) — null jab HSD missing ho.</summary>
    public double? MarketRate { get; init; }

    public double? RetailRate { get; init; }

    /// <summary>Whole-rupee amounts (Tons x exact rate, rounded half-up) — Market + Retail = Expected, hamesha exact.</summary>
    public double? MarketExpected { get; init; }

    public double? RetailExpected { get; init; }

    /// <summary>Split view ke liye actual (Tons x approved Market/Retail rate) — null jab split available na ho.</summary>
    public double? MarketActual { get; init; }

    public double? RetailActual { get; init; }

    /// <summary>Us din ka DB-applicable freight total (freight_rates covering period) — zero-ton din par
    /// Freight column me yehi dikhta hai (0 nahi), warna 07-21-Nov jaise din "Freight 0" jhoot bolte.</summary>
    public double? ApplicableRate { get; init; }

    public double ActualRate => Tons > 0 ? ActualAmount / Tons : ApplicableRate ?? 0;

    public double? ExpectedRate => MarketRate + RetailRate;

    public double? ExpectedAmount => MarketExpected + RetailExpected;

    /// <summary>Actual - Expected. Negative = freight shortfall (RED), positive = excess received (GREEN).
    /// Sign convention app-wide same hai — Daily Impact period summary aur Calculator panel bhi
    /// Actual - Expected use karte hain (2026-12-02 user ruling).</summary>
    public double? Difference => ActualAmount - ExpectedAmount;

    public double? MarketDifference => MarketActual - MarketExpected;

    public double? RetailDifference => RetailActual - RetailExpected;
}

/// <summary>Ek mahine ki poori Freight Impact report — screen preview aur print dono isi se banti hain.</summary>
public sealed class FreightImpactReport
{
    public int Year { get; init; }

    public int Month { get; init; }

    /// <summary>Sirf wo din jin me Excel me trips hain (date order).</summary>
    public IReadOnlyList<FreightImpactDay> Days { get; init; } = Array.Empty<FreightImpactDay>();

    /// <summary>Market / Retail alag dikhana tabhi sahi hai jab Excel ka Freight column approved current total ke barabar ho.</summary>
    public bool SplitAvailable { get; init; }

    public string MonthLabel =>
        new DateOnly(Year, Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public int Trips => Days.Sum(d => d.Trips);

    public double Tons => Days.Sum(d => d.Tons);

    public double ActualAmount => Days.Sum(d => d.ActualAmount);

    public double ExpectedAmount => Days.Sum(d => d.ExpectedAmount ?? 0);

    public double Difference => Days.Sum(d => d.Difference ?? 0);

    public double MarketActual => Days.Sum(d => d.MarketActual ?? 0);

    public double RetailActual => Days.Sum(d => d.RetailActual ?? 0);

    public double MarketExpected => Days.Sum(d => d.MarketExpected ?? 0);

    public double RetailExpected => Days.Sum(d => d.RetailExpected ?? 0);

    public double MarketDifference => Days.Sum(d => d.MarketDifference ?? 0);

    public double RetailDifference => Days.Sum(d => d.RetailDifference ?? 0);

    /// <summary>Weighted average actual freight per ton.</summary>
    public double ActualRate => Tons > 0 ? ActualAmount / Tons : 0;

    public DateOnly? FirstDate => Days.Count > 0 ? Days[0].Date : null;

    public DateOnly? LastDate => Days.Count > 0 ? Days[^1].Date : null;

    /// <summary>Jin dinon ka HSD rate database me nahi — in ka expected calculate NAHI hota (koi invention nahi).</summary>
    public IReadOnlyList<DateOnly> MissingHsdDates =>
        Days.Where(d => d.Hsd is null).Select(d => d.Date).ToList();
}

/// <summary>Freight Impact ki manual rozana entry (DB freight_impact_days se).</summary>
public sealed class FreightImpactSavedEntry
{
    public long Id { get; init; }
    public DateOnly Date { get; init; }
    public double Tons { get; init; }
    public int? Trips { get; init; }
}
