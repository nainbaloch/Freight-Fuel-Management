namespace BGLFreightFuel.Services.Calculation;

/// <summary>
/// Single calculation engine — UI, reports, email sab isi ko use karenge
/// (handover rule: "Calculation, UI, email, PDF aur Excel same calculation engine").
/// Python bgl_app.py ke calculate() + CalculatorScreen.compute() ka port.
/// </summary>
public interface IFreightCalculator
{
    /// <summary>Market + cumulative Retail recommendation (rounding sirf approved integer-rupee rule par).</summary>
    RecommendationResult CalculateRecommendation(double dieselRate, CalculationSettings? settings = null);

    /// <summary>
    /// 6-step expected freight — full precision, koi rounding nahi. Unconfirmed basis
    /// par BASIS PENDING result deta hai (variance compute nahi hoti, kuch invent nahi hota).
    /// </summary>
    ExpectedFreightResult CalculateExpectedFreight(ExpectedFreightRequest request);
}
