// Demo script — run with: dotnet script DemoReport.cs (or add to a test project)
using BGLFreightFuel.Services.Reports;
using System.Globalization;
using System.IO;

var culture = CultureInfo.InvariantCulture;

// ──────────────────────────────────────────────────────────────────────
// INPUT PARAMETERS (from reference images)
// ──────────────────────────────────────────────────────────────────────

var dieselParams = new CombinedReportGenerator.DieselFreightParameters(
    Period: "October -> 14,December 2026",
    Route: "Faisalabad-Surrounding",
    DieselRateStart: 243.84m,
    DieselRateEnd: 251.77m,
    DieselChange: 7.93m,
    DieselChangePct: 3.25m,
    MarketFreightStart: 2969m,
    MarketFreightEnd: 3044m,
    MarketFreightChange: 75m,
    MarketFreightChangePct: 2.53m,
    RetailFreightStart: 3544m,
    RetailFreightEnd: 3625m,
    RetailFreightChange: 81m,
    RetailFreightChangePct: 2.29m
);

var benefitParams = new CombinedReportGenerator.FreightBenefitParameters(
    Period: "October -> 14,December 2026",
    Route: "Faisalabad-Surrounding",
    DispatchVolumeTons: 22835m,
    BenefitPerTon: 75m
);

var benefitResults = CombinedReportGenerator.ComputeBenefit(benefitParams);

// ──────────────────────────────────────────────────────────────────────
// 1. CONSOLE OUTPUT
// ──────────────────────────────────────────────────────────────────────
Console.WriteLine(CombinedReportGenerator.ToConsole(dieselParams, benefitParams, benefitResults));

// ──────────────────────────────────────────────────────────────────────
// 2. EXCEL OUTPUT (Combined - 2 sheets)
// ──────────────────────────────────────────────────────────────────────
var wb = CombinedReportGenerator.ToExcel(dieselParams, benefitParams, benefitResults);
var excelPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Combined_Freight_Report.xlsx");
wb.SaveAs(excelPath);
Console.WriteLine($"\n✅ Excel saved to: {excelPath}");

// ──────────────────────────────────────────────────────────────────────
// 3. HTML OUTPUT
// ──────────────────────────────────────────────────────────────────────
var html = CombinedReportGenerator.ToHtml(dieselParams, benefitParams, benefitResults);
var htmlPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Combined_Freight_Report.html");
File.WriteAllText(htmlPath, html);
Console.WriteLine($"✅ HTML saved to: {htmlPath}");

// ──────────────────────────────────────────────────────────────────────
// 4. INDIVIDUAL FREIGHT BENEFIT EXCEL (standalone)
//    Note: Need to convert to FreightBenefitAnalysisGenerator types
// ──────────────────────────────────────────────────────────────────────
var standaloneParams = new FreightBenefitAnalysisGenerator.Parameters(
    Period: benefitParams.Period,
    Route: benefitParams.Route,
    DispatchVolumeTons: benefitParams.DispatchVolumeTons,
    BenefitPerTon: benefitParams.BenefitPerTon
);
var standaloneResults = FreightBenefitAnalysisGenerator.Compute(standaloneParams);
var wb2 = FreightBenefitAnalysisGenerator.ToExcel(standaloneParams, standaloneResults);
var excelPath2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Freight_Benefit_Analysis.xlsx");
wb2.SaveAs(excelPath2);
Console.WriteLine($"✅ Standalone Benefit Excel saved to: {excelPath2}");