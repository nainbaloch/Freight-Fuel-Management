namespace BGLFreightFuel.Services.Calculation;

/// <summary>
/// Daily diesel rate se Market + cumulative Retail recommendation — Python
/// bgl_app.calculate() ka exact C# port. Percentage fields FRACTIONS me hain
/// (full precision, e.g. -0.0239 = -2.39%); sirf CalculatedMarket/Retail rounded
/// hain (approved display-rounding rule, Decimal ROUND_HALF_UP parity).
/// </summary>
public class RecommendationResult
{
    public double DieselRate { get; init; }

    /// <summary>(Diesel − MarketBase) / MarketBase — full precision fraction.</summary>
    public double MarketChangePct { get; init; }

    /// <summary>MarketChangePct × PassThrough — full precision fraction.</summary>
    public double MarketImpactPct { get; init; }

    /// <summary>ROUND_HALF_UP(CurrentMarket × (1 + MarketImpactPct)) — approved integer rupees.</summary>
    public long CalculatedMarket { get; init; }

    /// <summary>(Diesel − RetailBase) / RetailBase — full precision fraction (cumulative).</summary>
    public double CumulativeChangePct { get; init; }

    /// <summary>CumulativeChangePct × PassThrough — full precision fraction.</summary>
    public double RetailImpactPct { get; init; }

    /// <summary>ROUND_HALF_UP(OriginalRetail × (1 + RetailImpactPct)) — approved integer rupees.</summary>
    public long CalculatedRetail { get; init; }

    /// <summary>CalculatedMarket + CalculatedRetail — combined recommendation.</summary>
    public long Recommended { get; init; }

    /// <summary>CurrentTotal − Recommended (negative = recommended current se upar hai).</summary>
    public double Impact { get; init; }

    // ----- Exact-precision outputs (BUSINESS_RULES §4: internal full precision,
    // display rounding per approved format). Approved 4-part report template (21/24/28-Oct)
    // 2-decimal format isi par chalta hai — rounding rule Python parity me hi rehti hai. -----

    /// <summary>Unrounded market — CurrentMarket × (1 + MarketImpactPct).</summary>
    public double CalculatedMarketExact { get; init; }

    /// <summary>Unrounded retail — RetailBase × (1 + RetailImpactPct).</summary>
    public double CalculatedRetailExact { get; init; }

    /// <summary>CalculatedMarketExact + CalculatedRetailExact — combined recommendation, unrounded.</summary>
    public double RecommendedExact { get; init; }

    /// <summary>RecommendedExact − CurrentTotal (positive = recommended current se upar — approved report convention).</summary>
    public double NetImpactExact { get; init; }
}
