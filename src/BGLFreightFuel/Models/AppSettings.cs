namespace BGLFreightFuel.Models;

/// <summary>
/// appsettings.json bindings. Business constants (pass-through, baselines) Step 3 me
/// database-seeded honge; yahan sirf application-level settings hain.
/// </summary>
public class AppSettings
{
    public string AppTitle { get; set; } = "BGL Freight & Fuel Monitoring System";

    public string Publisher { get; set; } = "Bridgeline Global Logistics Pvt Ltd";

    public string ReportsFolderName { get; set; } = "Reports";

    public string LogsFolderName { get; set; } = "Logs";

    /// <summary>Approved business default: HSD movement ka 50% freight par pass-through hota hai.</summary>
    public double DefaultPassThrough { get; set; } = 0.5;
}
