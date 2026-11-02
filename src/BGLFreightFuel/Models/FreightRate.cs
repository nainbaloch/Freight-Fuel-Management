namespace BGLFreightFuel.Models;

/// <summary>
/// Freight revision record — approved workbook "Freight" sheet ki mirror.
/// HSD basis fields Business Rules §5/§13 ke mutabiq; unconfirmed basis hamesha
/// "BASIS PENDING" rehta hai (kabhi fabricate nahi hota).
/// Mapping logic Step 2b (workbook importer) me aayegi — ye sirf data contract hai.
/// </summary>
public class FreightRate
{
    public long Id { get; set; }

    /// <summary>Business key — one approved record per effective date (BUSINESS_RULES §19).</summary>
    public DateOnly EffectiveDate { get; set; }

    public double? OldMarket { get; set; }
    public double? NewMarket { get; set; }
    public double? IncMarket { get; set; }
    public double? PctMarket { get; set; }
    public double? OldRetail { get; set; }
    public double? NewRetail { get; set; }
    public double? IncRetail { get; set; }
    public double? PctRetail { get; set; }
    public double? TotalFreight { get; set; }

    /// <summary>Official announcement text (Urdu/English) — preserve as-is.</summary>
    public string Remarks { get; set; } = string.Empty;

    /// <summary>Workbook Freight!D — revision period end. ISO date, ya raw text (e.g. "today") jab unparseable ho.</summary>
    public string? PeriodEnd { get; set; }

    /// <summary>"CONFIRMED" ya "BASIS PENDING" — unconfirmed basis kabhi invent nahi hoga.</summary>
    public string HsdBasisStatus { get; set; } = "BASIS PENDING";

    public DateOnly? HsdBasisStart { get; set; }
    public DateOnly? HsdBasisEnd { get; set; }
    public double? HsdBasisOldRate { get; set; }
    public double? HsdBasisNewRate { get; set; }

    public string SourceUrl { get; set; } = string.Empty;

    /// <summary>Anomaly/review flags: INVALID DATE, TOTAL MISMATCH, BLANK FIELD — source values kabhi replace nahi hote.</summary>
    public string DataFlag { get; set; } = string.Empty;

    /// <summary>Traceability: original workbook sheet aur row number.</summary>
    public string SourceSheet { get; set; } = string.Empty;
    public long? SourceRow { get; set; }

    public string SyncStatus { get; set; } = "local";
}
