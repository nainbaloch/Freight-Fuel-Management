namespace BGLFreightFuel.Services.Database.Migrations;

/// <summary>
/// Step 2b traceability migration — ADDITIVE ONLY (M001 kabhi modify nahi hoti).
/// Schema gaps jo source preservation ke liye zaroori the (Step 2b mandate §2):
/// 1. freight_rates.period_end        — workbook Freight!D (revision period end, "today" text bhi ho sakta hai)
/// 2. source_sheet + source_row       — har imported row ka original sheet/row traceability
/// 3. data_flag on freight/daily      — anomaly flags (hsd_rates me M001 se tha)
/// 4. import_runs                     — failed import ka clearly recorded status
/// 5. ux_hsd_rates_source             — HSD idempotency identity (source_sheet, source_row);
///                                      start_date par unique index NAHI hai (anomaly rows preserved)
/// </summary>
public class M002_ImportTraceability : IMigration
{
    public int Version => 2;

    public string Description => "Import traceability: period_end, source_sheet/source_row, data_flag on freight/daily, import_runs, hsd source identity index";

    public string UpSql => """
        ALTER TABLE freight_rates ADD COLUMN period_end TEXT;
        ALTER TABLE freight_rates ADD COLUMN source_sheet TEXT NOT NULL DEFAULT '';
        ALTER TABLE freight_rates ADD COLUMN source_row INTEGER;
        ALTER TABLE freight_rates ADD COLUMN data_flag TEXT NOT NULL DEFAULT '';

        ALTER TABLE hsd_rates ADD COLUMN source_sheet TEXT NOT NULL DEFAULT '';
        ALTER TABLE hsd_rates ADD COLUMN source_row INTEGER;

        ALTER TABLE daily_impact ADD COLUMN source_sheet TEXT NOT NULL DEFAULT '';
        ALTER TABLE daily_impact ADD COLUMN source_row INTEGER;
        ALTER TABLE daily_impact ADD COLUMN data_flag TEXT NOT NULL DEFAULT '';

        CREATE TABLE IF NOT EXISTS import_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            started_at TEXT NOT NULL,
            finished_at TEXT,
            workbook_path TEXT NOT NULL,
            workbook_sha256 TEXT NOT NULL,
            status TEXT NOT NULL,
            rows_inserted INTEGER NOT NULL DEFAULT 0,
            rows_updated INTEGER NOT NULL DEFAULT 0,
            rows_unchanged INTEGER NOT NULL DEFAULT 0,
            rows_flagged INTEGER NOT NULL DEFAULT 0,
            error TEXT,
            detail TEXT NOT NULL DEFAULT ''
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_hsd_rates_source
            ON hsd_rates(source_sheet, source_row)
            WHERE deleted_at IS NULL AND source_row IS NOT NULL;
        """;
}
