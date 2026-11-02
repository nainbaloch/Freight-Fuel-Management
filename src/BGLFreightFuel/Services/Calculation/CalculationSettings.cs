namespace BGLFreightFuel.Services.Calculation;

/// <summary>
/// Approved calculation baselines (Automation Settings sheet + AI Audit "Locked" rows se,
/// pre-implementation audit me verified). Python app ke D_* constants ka C# mirror.
/// Baselines sirf approved change se badalte hain — change-controlled values hain.
/// </summary>
public class CalculationSettings
{
    /// <summary>Market HSD baseline — HSD at latest approved Market Freight revision (14-Sep-2026).</summary>
    public double MarketDieselBase { get; init; } = 403.32;

    /// <summary>Current Market Base Rate (approved implemented).</summary>
    public double MarketRate { get; init; } = 3128;

    /// <summary>Current Retail Rate (approved implemented).</summary>
    public double RetailRate { get; init; } = 575;

    /// <summary>Current Combined Freight (implemented; recommendation se auto-change nahi hota).</summary>
    public double CurrentTotal { get; init; } = 3703;

    /// <summary>Original Retail Base (approved).</summary>
    public double RetailBase { get; init; } = 500;

    /// <summary>Diesel freight pass-through — locked business rule (50%).</summary>
    public double PassThrough { get; init; } = 0.5;

    /// <summary>Retail cumulative diesel base (Nov-2024).</summary>
    public double RetailDieselBase { get; init; } = 255.14;

    /// <summary>Approved defaults — golden tests isi par chalte hain.</summary>
    public static CalculationSettings ApprovedDefaults { get; } = new();
}
