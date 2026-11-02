namespace BGLFreightFuel.Services.Database;

/// <summary>Audit table ki ek computed row — web computeAuditRows ka exact barabar.</summary>
public class AuditRow
{
    public DateOnly Date { get; init; }
    public string BasisLabel { get; init; } = "Pending";
    public double? OldHsd { get; init; }
    public double? NewHsd { get; init; }
    public double? HsdDiff { get; init; }

    /// <summary>Web hp — basis rounded pct (2dp).</summary>
    public double? HsdPct { get; init; }
    public double? OldFreight { get; init; }

    /// <summary>Web ep — hp × impact.</summary>
    public double? ExpectedPct { get; init; }
    public double? ExpectedIncDec { get; init; }
    public double? ExpectedNewFreight { get; init; }
    public double ActualFreight { get; init; }
    public double? ActualIncDec { get; init; }
    public double? ActualPct { get; init; }
    public double? VariancePp { get; init; }
    public string Status { get; init; } = "Basis Pending";
    public string Note { get; init; } = string.Empty;
    public string BasisSource { get; init; } = string.Empty;
}

/// <summary>
/// Web tool ke status() + computeAuditRows ka pure C# port — thresholds identical:
/// |actual% − expected%| ≤ 0.50pp → Aligned; opposite signs (both > 0.01) → Direction
/// Mismatch; warna magnitude se Over/Under Adjusted. Basis na ho → Basis Pending.
/// </summary>
public static class AuditEngine
{
    public const double TolerancePp = 0.50;

    public static AuditRow Build(FreightAuditItem f, double impactPct)
    {
        if (f.Basis is null)
        {
            return new AuditRow
            {
                Date = f.Date,
                Status = "Basis Pending",
                ActualFreight = f.NewFreight,
                Note = f.Note,
            };
        }

        var b = f.Basis;
        var hp = b.Pct;
        var ep = hp * impactPct / 100.0; // web: impact = value/100 — ep = hp × (impact%/100)
        var er = (f.OldFreight ?? 0) * ep / 100.0;
        var actual = f.NewFreight - (f.OldFreight ?? 0);
        var ap = f.OldFreight is > 0 ? actual / f.OldFreight.Value * 100.0 : 0.0;

        return new AuditRow
        {
            Date = f.Date,
            BasisLabel = b.Label,
            OldHsd = b.OldHsd,
            NewHsd = b.NewHsd,
            HsdDiff = b.NewHsd - b.OldHsd,
            HsdPct = hp,
            OldFreight = f.OldFreight,
            ExpectedPct = ep,
            ExpectedIncDec = er,
            ExpectedNewFreight = (f.OldFreight ?? 0) + er,
            ActualFreight = f.NewFreight,
            ActualIncDec = actual,
            ActualPct = ap,
            VariancePp = ap - ep,
            Status = Classify(ap, ep),
            Note = f.Note,
            BasisSource = b.Source,
        };
    }

    /// <summary>Web status() — exact thresholds (BUSINESS_RULES §2/§8, tolerance locked ±0.50pp).</summary>
    public static string Classify(double actualPct, double expectedPct)
    {
        if (Math.Abs(actualPct - expectedPct) <= TolerancePp) return "Aligned";
        if (Math.Sign(actualPct) != Math.Sign(expectedPct) && Math.Abs(actualPct) > 0.01 && Math.Abs(expectedPct) > 0.01)
        {
            return "Direction Mismatch";
        }

        return Math.Abs(actualPct) > Math.Abs(expectedPct) ? "Over Adjusted" : "Under Adjusted";
    }
}
