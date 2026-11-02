using BGLFreightFuel.Services.Calculation;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Step 3 golden-value tests — har golden constant ACTUAL Python implementation se
/// run kar ke capture hui hai (Pre_Implementation_Audit/step3_python_reference.py,
/// settings approved workbook se read-only read hue). Python reference edit NAHI hui.
/// </summary>
public class FreightCalculatorTests
{
    private readonly FreightCalculator _calc = new();

    // ---------- Golden values: recommendation engine (Python reference output) ----------

    [Theory]
    [InlineData(393.66, 3091, 636, 3727, -24.0)]   // 24-Oct-2026 latest HSD
    [InlineData(402.24, 3124, 644, 3768, -65.0)]   // 30-Sep-2026 — handover doc regression set
    [InlineData(390.11, 3077, 632, 3709, -6.0)]    // 22-Oct-2026 — Daily Impact last row
    [InlineData(409.42, 3152, 651, 3803, -100.0)]  // 15-Sep-2026 — Daily Impact first row
    public void Recommendation_Golden_Values_Match_Python_Reference(
        double rate, long market, long retail, long recommended, double impact)
    {
        var r = _calc.CalculateRecommendation(rate);

        r.CalculatedMarket.Should().Be(market);
        r.CalculatedRetail.Should().Be(retail);
        r.Recommended.Should().Be(recommended);
        r.Impact.Should().Be(impact);
        r.Recommended.Should().Be(r.CalculatedMarket + r.CalculatedRetail);
    }

    [Fact]
    public void Recommendation_Full_Precision_Percents_Match_Python_Reference()
    {
        var r = _calc.CalculateRecommendation(393.66);

        // Python: mchg=-0.02395120499851227 mimp=-0.011975602499256135
        //         cchg=0.5429176138590579  rimp=0.27145880692952895
        r.MarketChangePct.Should().BeApproximately(-0.02395120499851227, 1e-15);
        r.MarketImpactPct.Should().BeApproximately(-0.011975602499256135, 1e-15);
        r.CumulativeChangePct.Should().BeApproximately(0.5429176138590579, 1e-15);
        r.RetailImpactPct.Should().BeApproximately(0.27145880692952895, 1e-15);
    }

    [Fact]
    public void Market_And_Retail_Baselines_Stay_Separate()
    {
        // 402.24: Market baseline (403.32) se NEECHE → market girta hai (3124),
        // Retail cumulative base (255.14) se UPAR → retail barhta hai (644).
        // Agar baselines substitute hotin to dono ek hi direction me jate.
        var r = _calc.CalculateRecommendation(402.24);

        r.CalculatedMarket.Should().BeLessThan(3128, "402.24 < 403.32 market base");
        r.CalculatedRetail.Should().BeGreaterThan(500, "402.24 > 255.14 retail base (cumulative)");
    }

    [Fact]
    public void No_Change_At_Market_Base_Keeps_Current_Market()
    {
        var r = _calc.CalculateRecommendation(403.32);

        r.MarketChangePct.Should().Be(0);
        r.CalculatedMarket.Should().Be(3128);
    }

    [Fact]
    public void No_Change_At_Retail_Base_Keeps_Original_Retail()
    {
        var r = _calc.CalculateRecommendation(255.14);

        r.CumulativeChangePct.Should().Be(0);
        r.CalculatedRetail.Should().Be(500);
    }

    [Fact]
    public void Positive_And_Negative_HSD_Changes_Move_Recommendation_Opposite_To_Impact()
    {
        var positive = _calc.CalculateRecommendation(409.42);   // > 403.32
        var negative = _calc.CalculateRecommendation(393.66);   // < 403.32

        positive.CalculatedMarket.Should().BeGreaterThan(3128);
        negative.CalculatedMarket.Should().BeLessThan(3128);
        positive.Impact.Should().BeNegative("recommended > current_total → impact negative (red rule)");
    }

    [Fact]
    public void Recommended_Below_Current_Produces_Positive_Impact()
    {
        // Kam diesel → kam recommendation → current_total se neeche → impact positive.
        var r = _calc.CalculateRecommendation(380.0);

        r.Recommended.Should().BeLessThan(3703);
        r.Impact.Should().BePositive();
    }

    // ---------- Rounding (Decimal ROUND_HALF_UP parity) ----------

    [Fact]
    public void Rounding_Uses_Half_Up_Away_From_Zero()
    {
        // Custom settings: 10 × (1 + 1 × 0.05) = 10.5 → HALF_UP → 11 (na banker's rounding).
        var settings = new CalculationSettings
        {
            MarketRate = 10, MarketDieselBase = 100, PassThrough = 1,
            RetailBase = 10, RetailDieselBase = 100,
            CurrentTotal = 20,
        };

        var r = _calc.CalculateRecommendation(105, settings);

        r.CalculatedMarket.Should().Be(11, "10.5 → ROUND_HALF_UP → 11 (Python Decimal parity)");
        r.CalculatedRetail.Should().Be(11);
    }

    [Fact]
    public void Only_Market_And_Retail_Are_Rounded_Percents_Stay_Full_Precision()
    {
        var r = _calc.CalculateRecommendation(402.24);

        // Agar percents bhi round hotin to ye exact Python values match na kartin.
        r.MarketChangePct.Should().BeApproximately(-0.002677774471883329, 1e-15);
        r.CumulativeChangePct.Should().BeApproximately(0.5765462099239634, 1e-15);
    }

    // ---------- Invalid inputs (explicit reject, zero-substitution nahi) ----------

    [Theory]
    [InlineData(0)]
    [InlineData(-402.24)]
    public void Zero_Or_Negative_Diesel_Rate_Is_Rejected(double rate)
    {
        var act = () => _calc.CalculateRecommendation(rate);
        act.Should().Throw<ArgumentException>().WithMessage("*Invalid diesel rate or calculation settings*");
    }

    [Fact]
    public void Zero_Market_Baseline_Is_Rejected()
    {
        var settings = new CalculationSettings { MarketDieselBase = 0 };
        var act = () => _calc.CalculateRecommendation(400, settings);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Zero_Retail_Baseline_Is_Rejected()
    {
        var settings = new CalculationSettings { RetailDieselBase = 0 };
        var act = () => _calc.CalculateRecommendation(400, settings);
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void PassThrough_Outside_Zero_One_Is_Rejected(double passThrough)
    {
        var settings = new CalculationSettings { PassThrough = passThrough };
        var act = () => _calc.CalculateRecommendation(400, settings);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Nan_And_Infinity_Inputs_Are_Rejected()
    {
        var act1 = () => _calc.CalculateRecommendation(double.NaN);
        var act2 = () => _calc.CalculateRecommendation(double.PositiveInfinity);
        act1.Should().Throw<ArgumentException>();
        act2.Should().Throw<ArgumentException>();
    }

    // ---------- Expected freight (6-step) golden values ----------

    [Fact]
    public void ExpectedFreight_Golden_14Sep2026_Basis_Matches_Python_Reference()
    {
        // Python: d=5.28, p=1.3264998492613738, imp=0.6632499246306868,
        //         er=20.21585770274333, en=3068.2158577027435, diff=59.784142297256494
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        {
            OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 3048,
            ImpactPercent = 50, ActualFreight = 3128,
        });

        r.BasisStatus.Should().Be("CONFIRMED");
        r.HsdDifference.Should().BeApproximately(5.28, 1e-12);
        r.HsdChangePercent.Should().BeApproximately(1.3264998492613738, 1e-12);
        r.ExpectedFreightChangePercent.Should().BeApproximately(0.6632499246306868, 1e-12);
        r.ExpectedIncDec.Should().BeApproximately(20.21585770274333, 1e-12);
        r.ExpectedNewFreight.Should().BeApproximately(3068.2158577027435, 1e-12);
        r.ActualVsExpectedDifference.Should().BeApproximately(59.784142297256494, 1e-12);
        // Full precision preserved — expected value integer par rounded NAHI hai (display rounding only).
        r.ExpectedNewFreight!.Value.Should().BeInRange(3068.21, 3068.22);
    }

    [Fact]
    public void ExpectedFreight_Golden_25Jul2026_Basis_Matches_Python_Reference()
    {
        // Python: p=0.9652303754266224, imp=0.4826151877133112,
        //         er=14.517064846416401, en=3022.5170648464164, diff=75.48293515358364
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        {
            OldHsd = 375.04, CurrentHsd = 378.66, OldFreight = 3008,
            ImpactPercent = 50, ActualFreight = 3098,
        });

        r.HsdChangePercent.Should().BeApproximately(0.9652303754266224, 1e-12);
        r.ExpectedFreightChangePercent.Should().BeApproximately(0.4826151877133112, 1e-12);
        r.ExpectedIncDec.Should().BeApproximately(14.517064846416401, 1e-12);
        r.ExpectedNewFreight.Should().BeApproximately(3022.5170648464164, 1e-12);
        r.ActualVsExpectedDifference.Should().BeApproximately(75.48293515358364, 1e-12);
    }

    [Fact]
    public void ExpectedFreight_Without_Actual_Computes_Expected_Only()
    {
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        {
            OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 3048, ImpactPercent = 50,
        });

        r.BasisStatus.Should().Be("CONFIRMED");
        r.ExpectedNewFreight.Should().NotBeNull();
        r.ActualFreight.Should().BeNull();
        r.ActualVsExpectedDifference.Should().BeNull("actual missing — no variance");
        r.AuditStatus.Should().BeNull("status ke liye actual zaroori hai");
    }

    [Fact]
    public void ExpectedFreight_Without_Basis_Returns_Basis_Pending_Without_Invention()
    {
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        {
            OldFreight = 3048, ImpactPercent = 50, ActualFreight = 3128,
        });

        r.BasisStatus.Should().Be("BASIS PENDING");
        r.HsdDifference.Should().BeNull();
        r.HsdChangePercent.Should().BeNull();
        r.ExpectedNewFreight.Should().BeNull();
        r.ActualVsExpectedDifference.Should().BeNull("basis ke baghair audit result imply nahi hota");
        r.AuditStatus.Should().BeNull();
    }

    [Fact]
    public void ExpectedFreight_Zero_Old_Hsd_Is_Safely_Rejected()
    {
        var act = () => _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 0, CurrentHsd = 403.32, OldFreight = 3048 });
        act.Should().Throw<ArgumentException>().WithMessage("*Old HSD is missing or zero*");
    }

    [Fact]
    public void ExpectedFreight_Zero_Current_Hsd_And_Zero_Old_Freight_Are_Rejected()
    {
        var act1 = () => _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 398.04, CurrentHsd = 0, OldFreight = 3048 });
        var act2 = () => _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 0 });
        act1.Should().Throw<ArgumentException>().WithMessage("*Current HSD*");
        act2.Should().Throw<ArgumentException>().WithMessage("*Old Freight*");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void ExpectedFreight_Impact_Outside_0_To_100_Is_Rejected(double impact)
    {
        var act = () => _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 3048, ImpactPercent = impact });
        act.Should().Throw<ArgumentException>().WithMessage("*Impact percent*");
    }

    [Fact]
    public void ExpectedFreight_Zero_Impact_Is_Valid_Per_Business_Rules()
    {
        // BUSINESS_RULES: "0% is allowed" — zero pass-through legitimate setting hai.
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 3048, ImpactPercent = 0, ActualFreight = 3048 });

        r.ExpectedFreightChangePercent.Should().Be(0);
        r.ExpectedNewFreight.Should().Be(3048);
        r.ActualVsExpectedDifference.Should().Be(0);
        r.AuditStatus.Should().Be("Aligned");
    }

    // ---------- Audit status classification (BUSINESS_RULES §8, tolerance ±0.50pp) ----------

    [Fact]
    public void Audit_Status_Aligned_Within_Tolerance()
    {
        // f=1000, o=100, n=101 → expected +0.5%; actual +0.55% → diff 0.05pp ≤ 0.50
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 101, OldFreight = 1000, ImpactPercent = 50, ActualFreight = 1005.5 });

        r.AuditStatus.Should().Be("Aligned");
    }

    [Fact]
    public void Audit_Status_Aligned_At_Exact_Tolerance_Boundary()
    {
        // actual +1.0% vs expected +0.5% → diff exactly 0.50pp → Aligned (<= tolerance)
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 101, OldFreight = 1000, ImpactPercent = 50, ActualFreight = 1010 });

        r.AuditStatus.Should().Be("Aligned");
    }

    [Fact]
    public void Audit_Status_Over_Adjusted()
    {
        // actual +1.2% vs expected +0.5% → diff 0.7pp; movement +12 vs +5 → over
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 101, OldFreight = 1000, ImpactPercent = 50, ActualFreight = 1012 });

        r.AuditStatus.Should().Be("Over Adjusted");
    }

    [Fact]
    public void Audit_Status_Under_Adjusted()
    {
        // impact 100 → expected +2%; actual +0.8% → diff 1.2pp; movement +8 vs +20 → under
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 102, OldFreight = 1000, ImpactPercent = 100, ActualFreight = 1008 });

        r.AuditStatus.Should().Be("Under Adjusted");
    }

    [Fact]
    public void Audit_Status_Direction_Mismatch()
    {
        // expected +1% lekin actual negative — opposite directions, dono non-zero
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 102, OldFreight = 1000, ImpactPercent = 50, ActualFreight = 995 });

        r.AuditStatus.Should().Be("Direction Mismatch");
    }

    [Fact]
    public void Audit_Status_Zero_Actual_Movement_Is_Not_Direction_Mismatch()
    {
        // actual movement 0 ("materially non-zero" nahi) → mismatch NAHI, under banta hai
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 100, CurrentHsd = 102, OldFreight = 1000, ImpactPercent = 50, ActualFreight = 1000 });

        r.AuditStatus.Should().Be("Under Adjusted");
    }

    // ---------- Actual vs Expected separation ----------

    [Fact]
    public void Actual_Freight_Is_Never_Overwritten_By_Expected()
    {
        // Actual management rate (3128) result me waise hi wapas aata hai —
        // expected (3068.21...) usay overwrite NAHI karta (BUSINESS_RULES §7).
        var r = _calc.CalculateExpectedFreight(new ExpectedFreightRequest
        { OldHsd = 398.04, CurrentHsd = 403.32, OldFreight = 3048, ImpactPercent = 50, ActualFreight = 3128 });

        r.ActualFreight.Should().Be(3128);
        r.ExpectedNewFreight.Should().BeApproximately(3068.2158577027435, 1e-9);
        r.ActualFreight.Should().NotBe(r.ExpectedNewFreight);
    }
}
