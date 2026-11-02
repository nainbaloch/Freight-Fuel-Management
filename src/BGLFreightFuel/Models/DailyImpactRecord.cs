namespace BGLFreightFuel.Models;

/// <summary>
/// Daily diesel impact record — approved workbook "Daily Impact" sheet ki mirror.
/// Sirf precalculated values store hoti hain; calculation Step 3 ke engine me hogi.
/// </summary>
public class DailyImpactRecord
{
    public long Id { get; set; }

    /// <summary>Business key — one record per calendar day.</summary>
    public DateOnly ImpactDate { get; set; }

    public double DieselRate { get; set; }
    public double CurrentRate { get; set; }

    public double? MarketChangePct { get; set; }
    public double? MarketImpactPct { get; set; }
    public double? CalculatedMarket { get; set; }
    public double? CumulativeChangePct { get; set; }
    public double? RetailImpactPct { get; set; }
    public double? CalculatedRetail { get; set; }
    public double? Recommended { get; set; }
    public double? Impact { get; set; }

    public string SourceUrl { get; set; } = string.Empty;

    /// <summary>e.g. "Official effective rate" / "Carry-forward from last PSO effective rate".</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Anomaly/review flags — source values kabhi replace nahi hote.</summary>
    public string DataFlag { get; set; } = string.Empty;

    /// <summary>Traceability: original workbook sheet aur row number.</summary>
    public string SourceSheet { get; set; } = string.Empty;
    public long? SourceRow { get; set; }

    public string SyncStatus { get; set; } = "local";
}
