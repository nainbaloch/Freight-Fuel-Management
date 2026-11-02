using System.Globalization;

namespace BGLFreightFuel.Services.Calculation;

/// <summary>
/// C# port of the approved Python calculation engine:
/// - bgl_app.calculate()            → CalculateRecommendation (Decimal ROUND_HALF_UP parity)
/// - CalculatorScreen.compute()     → CalculateExpectedFreight (6-step, full precision)
/// Formulas, operation order aur validation Python se step-by-step match karte hain.
/// </summary>
public class FreightCalculator : IFreightCalculator
{
    /// <summary>BUSINESS_RULES §8 audit tolerance — locked, change-control ke tabe.</summary>
    public const double AuditTolerancePercentagePoints = 0.50;

    public RecommendationResult CalculateRecommendation(double dieselRate, CalculationSettings? settings = null)
    {
        var s = settings ?? CalculationSettings.ApprovedDefaults;

        // Python: values finite + min(rate, mkt_base, ret_base) > 0 + 0 <= pass_through <= 1
        var values = new[] { dieselRate, s.MarketDieselBase, s.MarketRate, s.RetailBase, s.RetailDieselBase, s.PassThrough, s.CurrentTotal };
        if (values.Any(v => !double.IsFinite(v))
            || Math.Min(Math.Min(dieselRate, s.MarketDieselBase), s.RetailDieselBase) <= 0
            || s.PassThrough < 0 || s.PassThrough > 1)
        {
            throw new ArgumentException("Invalid diesel rate or calculation settings", nameof(dieselRate));
        }

        var mchg = (dieselRate - s.MarketDieselBase) / s.MarketDieselBase;
        var mimp = mchg * s.PassThrough;
        var marketExact = s.MarketRate * (1 + mimp);
        var market = RoundHalfUp(marketExact);

        var cchg = (dieselRate - s.RetailDieselBase) / s.RetailDieselBase;
        var rimp = cchg * s.PassThrough;
        var retailExact = s.RetailBase * (1 + rimp);
        var retail = RoundHalfUp(retailExact);

        var recommended = market + retail;
        var impact = s.CurrentTotal - recommended;

        return new RecommendationResult
        {
            DieselRate = dieselRate,
            MarketChangePct = mchg,
            MarketImpactPct = mimp,
            CalculatedMarket = market,
            CumulativeChangePct = cchg,
            RetailImpactPct = rimp,
            CalculatedRetail = retail,
            Recommended = recommended,
            Impact = impact,
            CalculatedMarketExact = marketExact,
            CalculatedRetailExact = retailExact,
            RecommendedExact = marketExact + retailExact,
            NetImpactExact = marketExact + retailExact - s.CurrentTotal,
        };
    }

    public ExpectedFreightResult CalculateExpectedFreight(ExpectedFreightRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Basis unconfirmed → BASIS PENDING: koi computation, koi invention nahi.
        if (request.OldHsd is null || request.CurrentHsd is null)
        {
            return new ExpectedFreightResult { BasisStatus = "BASIS PENDING" };
        }

        var o = request.OldHsd.Value;
        var n = request.CurrentHsd.Value;
        var f = request.OldFreight;

        // Python _validate(): o<=0 / n<=0 / f<=0 reject — zero/missing par percentage safe-reject hoti hai.
        if (!double.IsFinite(o) || o <= 0)
        {
            throw new ArgumentException("Old HSD is missing or zero.", nameof(request));
        }
        if (!double.IsFinite(n) || n <= 0)
        {
            throw new ArgumentException("Current HSD is missing or zero.", nameof(request));
        }
        if (!double.IsFinite(f) || f <= 0)
        {
            throw new ArgumentException("Old Freight is missing or zero.", nameof(request));
        }
        if (!double.IsFinite(request.ImpactPercent) || request.ImpactPercent < 0 || request.ImpactPercent > 100)
        {
            throw new ArgumentException("Impact percent must be between 0 and 100.", nameof(request));
        }

        // Python compute(): full precision, display rounding only.
        var d = n - o;
        var p = d / o * 100.0;
        var imp = p * request.ImpactPercent / 100.0;
        var er = f * imp / 100.0;
        var en = f + er;

        if (request.ActualFreight is not double a)
        {
            return new ExpectedFreightResult
            {
                BasisStatus = "CONFIRMED",
                HsdDifference = d,
                HsdChangePercent = p,
                ExpectedFreightChangePercent = imp,
                ExpectedIncDec = er,
                ExpectedNewFreight = en,
            };
        }

        if (!double.IsFinite(a))
        {
            throw new ArgumentException("Actual freight must be a finite number.", nameof(request));
        }

        var diff = a - en;
        return new ExpectedFreightResult
        {
            BasisStatus = "CONFIRMED",
            HsdDifference = d,
            HsdChangePercent = p,
            ExpectedFreightChangePercent = imp,
            ExpectedIncDec = er,
            ExpectedNewFreight = en,
            ActualFreight = a,
            ActualVsExpectedDifference = diff,
            AuditStatus = ClassifyAudit(f, a, en, imp),
        };
    }

    /// <summary>BUSINESS_RULES §8 status classification (tolerance locked ±0.50pp).</summary>
    private static string ClassifyAudit(double oldFreight, double actual, double expectedNew, double expectedChangePct)
    {
        var actualPct = (actual - oldFreight) / oldFreight * 100.0;
        var actualMovement = actual - oldFreight;
        var expectedMovement = expectedNew - oldFreight;

        if (Math.Abs(actualPct - expectedChangePct) <= AuditTolerancePercentagePoints)
        {
            return "Aligned";
        }

        var oppositeSigns = (actualMovement > 0 && expectedMovement < 0) || (actualMovement < 0 && expectedMovement > 0);
        if (oppositeSigns && actualMovement != 0 && expectedMovement != 0)
        {
            return "Direction Mismatch";
        }

        return Math.Abs(actualMovement) > Math.Abs(expectedMovement) ? "Over Adjusted" : "Under Adjusted";
    }

    /// <summary>
    /// Python: int(Decimal(str(value)).quantize(Decimal("1"), ROUND_HALF_UP)).
    /// str() shortest round-trip deta hai; .NET double.ToString() bhi (Core 3.0+) —
    /// same string → same decimal → same HALF_UP result. Binary-float artifacts
    /// string round-trip se pehle hi settle ho jate hain.
    /// </summary>
    private static long RoundHalfUp(double value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        var dec = decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return (long)decimal.Round(dec, 0, MidpointRounding.AwayFromZero);
    }
}
