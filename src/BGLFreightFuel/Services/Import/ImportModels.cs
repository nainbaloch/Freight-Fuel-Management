using System.Text;

namespace BGLFreightFuel.Services.Import;

/// <summary>Ek sheet ke import ke per-row counts aur issues.</summary>
public class SheetImportStats
{
    public string Sheet { get; init; } = string.Empty;
    public int RowsExamined { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Skipped { get; set; }
    public int Flagged { get; set; }
    public List<string> Issues { get; } = new();

    public override string ToString() =>
        $"{Sheet}: examined={RowsExamined} inserted={Inserted} updated={Updated} unchanged={Unchanged} skipped={Skipped} flagged={Flagged}";
}

/// <summary>
/// Inspectable reconciliation summary (Step 2b mandate §5) — commit se pehle/ke sath
/// available: counts, row-level issues, mapping, aur management-review conflicts.
/// </summary>
public class ImportReconciliation
{
    public string WorkbookPath { get; init; } = string.Empty;
    public string WorkbookSha256 { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; set; }
    public List<SheetImportStats> Sheets { get; } = new();

    /// <summary>Management review ke liye conflicts (C-1/C-2 class, anomalies) — silently resolve NAHI kiye jate.</summary>
    public List<string> Conflicts { get; } = new();

    /// <summary>Import process notes (e.g. sanitized temp copy usage) — business data se related nahi.</summary>
    public List<string> Notes { get; } = new();

    public const string MappingDescription =
        "Freight: C->effective_date, D->period_end (raw preserved; 'today' = INVALID DATE flag), " +
        "E->old_market, F/G->inc/pct_market (cached), H->new_market, I->old_retail, J/K->inc/new_retail, L->pct_retail (cached), " +
        "M->total_freight (cached), N->remarks; B('Freight' constant label) -> represented by source_sheet. " +
        "'-' in retail INC/New/Percent = approved no-change convention -> NULL (no flag). " +
        "HSD Fuel: C->start_date, D->end_date (raw preserved), E->old_rate, F->new_rate, G->inc (cached), " +
        "H->pct (cached; non-numeric text -> NULL + NON-NUMERIC flag, original text preserved in flag), I->remarks; B('HSD') -> source_sheet. " +
        "Daily Impact: A->impact_date, B->diesel_rate, C->current_rate, D..K->percent/calc columns (cached), L->source_url, M->status. " +
        "All rows: source_sheet + source_row traceability; formulas se CACHED values (koi recalculation nahi); " +
        "freight.hsd_basis_status hamesha 'BASIS PENDING' (workbook me basis columns nahi — infer NAHI hota).";

    public string SummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== BGL Workbook Import Reconciliation ===");
        sb.AppendLine($"Workbook : {WorkbookPath}");
        sb.AppendLine($"SHA256   : {WorkbookSha256}");
        sb.AppendLine($"Started  : {StartedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Finished : {FinishedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();
        foreach (var s in Sheets)
        {
            sb.AppendLine($"[{s.Sheet}] {s}");
            foreach (var issue in s.Issues) sb.AppendLine($"   FLAG {issue}");
        }
        sb.AppendLine();
        sb.AppendLine("Notes:");
        if (Notes.Count == 0) sb.AppendLine("   (none)");
        foreach (var n in Notes) sb.AppendLine($"   NOTE {n}");
        sb.AppendLine();
        sb.AppendLine("Conflicts requiring management review (silently resolve NAHI kiye):");
        if (Conflicts.Count == 0) sb.AppendLine("   (none)");
        foreach (var c in Conflicts) sb.AppendLine($"   CONFLICT {c}");
        sb.AppendLine();
        sb.AppendLine("Field mapping:");
        sb.AppendLine("   " + MappingDescription);
        return sb.ToString();
    }
}

/// <summary>Ek import run ka natija — failed import bhi clearly recorded status deta hai.</summary>
public class ImportResult
{
    public bool Success { get; init; }
    public string? Error { get; init; }
    public long RunId { get; init; }
    public ImportReconciliation Reconciliation { get; init; } = new();
}
