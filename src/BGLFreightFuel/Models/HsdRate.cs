namespace BGLFreightFuel.Models;

/// <summary>
/// HSD (High Speed Diesel) rate record — approved workbook "HSD Fuel" sheet ki mirror.
/// Unique index deliberately nahi lagta start_date par: workbook me documented
/// anomalies (duplicate-source rows) importer me visibly flag hongi, reject nahi hongi.
/// </summary>
public class HsdRate
{
    public long Id { get; set; }

    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    public double? OldRate { get; set; }
    public double? NewRate { get; set; }
    public double? Inc { get; set; }

    /// <summary>Fraction me full precision (e.g. 0.0133), display rounding sirf UI me.</summary>
    public double? Pct { get; set; }

    public string Remarks { get; set; } = string.Empty;

    /// <summary>e.g. "PSO POL Archive", "Carry-forward", "DUPLICATE SOURCE" flag.</summary>
    public string SourceUrl { get; set; } = string.Empty;

    public string DataFlag { get; set; } = string.Empty;

    /// <summary>Traceability: original workbook sheet aur row number (idempotency identity bhi).</summary>
    public string SourceSheet { get; set; } = string.Empty;
    public long? SourceRow { get; set; }

    public string SyncStatus { get; set; } = "local";
}
