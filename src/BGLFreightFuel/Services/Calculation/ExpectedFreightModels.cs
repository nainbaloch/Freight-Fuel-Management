namespace BGLFreightFuel.Services.Calculation;

/// <summary>
/// 6-step expected-freight input (BUSINESS_RULES §3 / Python CalculatorScreen.compute).
/// OldHsd/CurrentHsd null = HSD basis unconfirmed → BASIS PENDING (kuch invent nahi hota).
/// ImpactPercent percent units me hai (50 = 50%), 0 valid.
/// </summary>
public class ExpectedFreightRequest
{
    public double? OldHsd { get; init; }

    public double? CurrentHsd { get; init; }

    public double OldFreight { get; init; }

    public double ImpactPercent { get; init; } = 50.0;

    /// <summary>Management ka actual announced rate — null = variance compute nahi hogi.</summary>
    public double? ActualFreight { get; init; }
}

/// <summary>
/// Full-precision 6-step result. Koi bhi field rounded nahi hoti (rounding display-only).
/// AuditStatus BUSINESS_RULES §8 ke mutabiq (tolerance ±0.50 percentage points).
/// </summary>
public class ExpectedFreightResult
{
    /// <summary>"CONFIRMED" jab HSD basis diya gaya, warna "BASIS PENDING".</summary>
    public string BasisStatus { get; init; } = "BASIS PENDING";

    public double? HsdDifference { get; init; }

    /// <summary>HsdDifference / OldHsd × 100 — percent units.</summary>
    public double? HsdChangePercent { get; init; }

    /// <summary>HsdChangePercent × ImpactPercent / 100 — percent units.</summary>
    public double? ExpectedFreightChangePercent { get; init; }

    public double? ExpectedIncDec { get; init; }

    public double? ExpectedNewFreight { get; init; }

    public double? ActualFreight { get; init; }

    /// <summary>ActualFreight − ExpectedNewFreight — sirf jab actual diya gaya ho.</summary>
    public double? ActualVsExpectedDifference { get; init; }

    /// <summary>Aligned / Direction Mismatch / Over Adjusted / Under Adjusted — sirf jab actual aur basis dono hon.</summary>
    public string? AuditStatus { get; init; }
}
