using BGLFreightFuel.Services.Database;

namespace BGLFreightFuel.Services.Import;

/// <summary>
/// Approved master workbook (Freight, HSD Fuel, Daily Impact sheets) se local SQLite me
/// READ-ONLY import. Workbook kabhi save/modify nahi hota; formulas se cached values
/// leta hai (recalculation nahi); har row source_sheet + source_row se traceable.
/// </summary>
public interface IWorkbookImporter
{
    /// <summary>
    /// Idempotent: same workbook dobara import karne par duplicates nahi bante.
    /// Failure par transaction rollback + import_runs me 'failed' status record hota hai.
    /// </summary>
    ImportResult Import(string workbookPath, IDatabaseService database);
}
