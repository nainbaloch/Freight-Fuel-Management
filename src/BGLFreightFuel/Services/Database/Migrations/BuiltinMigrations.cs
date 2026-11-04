namespace BGLFreightFuel.Services.Database.Migrations;

/// <summary>
/// Built-in schema migrations, version order me. Naye schema changes sirf naye
/// M00N files me aayenge — approved/applied migrations kabhi edit nahi hongi.
/// </summary>
public static class BuiltinMigrations
{
    public static IReadOnlyList<IMigration> All { get; } = new IMigration[]
    {
        new M001_InitialSchema(),
        new M002_ImportTraceability(),
        new M004_PsoSyncIntegrity(),
        new M005_FreightImpactDays(),
    };
}

/// <summary>
/// Initial business schema. Design notes:
/// - freight_rates.effective_date = approved business key (BUSINESS_RULES §19: one record per
///   effective date) — unique partial index.
/// - hsd_rates par unique index NAHI: workbook me documented anomalies (duplicate-source rows)
///   hain jo import par visibly flagged hongi, silently reject/merge nahi hongi.
/// - Percentages fractions me store hote hain (full precision business rule).
/// - Common columns handover §3.2 ke mutabiq (audit + future offline sync ke liye).
/// </summary>
public class M001_InitialSchema : IMigration
{
    public int Version => 1;

    public string Description => "Initial schema: schema_version, freight_rates, hsd_rates, daily_impact, app_settings, audit_log";

    public string UpSql => """
        CREATE TABLE IF NOT EXISTS freight_rates (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            effective_date TEXT NOT NULL,
            old_market REAL,
            new_market REAL,
            inc_market REAL,
            pct_market REAL,
            old_retail REAL,
            new_retail REAL,
            inc_retail REAL,
            pct_retail REAL,
            total_freight REAL,
            remarks TEXT NOT NULL DEFAULT '',
            hsd_basis_status TEXT NOT NULL DEFAULT 'BASIS PENDING',
            hsd_basis_start TEXT,
            hsd_basis_end TEXT,
            hsd_basis_old_rate REAL,
            hsd_basis_new_rate REAL,
            source_url TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            created_by TEXT NOT NULL DEFAULT '',
            device_id TEXT NOT NULL DEFAULT '',
            version INTEGER NOT NULL DEFAULT 1,
            deleted_at TEXT,
            sync_status TEXT NOT NULL DEFAULT 'local'
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_freight_rates_effective_date
            ON freight_rates(effective_date) WHERE deleted_at IS NULL;

        CREATE TABLE IF NOT EXISTS hsd_rates (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            start_date TEXT NOT NULL,
            end_date TEXT,
            old_rate REAL,
            new_rate REAL,
            inc REAL,
            pct REAL,
            remarks TEXT NOT NULL DEFAULT '',
            source_url TEXT NOT NULL DEFAULT '',
            data_flag TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            created_by TEXT NOT NULL DEFAULT '',
            device_id TEXT NOT NULL DEFAULT '',
            version INTEGER NOT NULL DEFAULT 1,
            deleted_at TEXT,
            sync_status TEXT NOT NULL DEFAULT 'local'
        );

        CREATE INDEX IF NOT EXISTS ix_hsd_rates_start_date ON hsd_rates(start_date);

        CREATE TABLE IF NOT EXISTS daily_impact (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            impact_date TEXT NOT NULL,
            diesel_rate REAL NOT NULL,
            current_rate REAL NOT NULL,
            market_change_pct REAL,
            market_impact_pct REAL,
            calculated_market REAL,
            cumulative_change_pct REAL,
            retail_impact_pct REAL,
            calculated_retail REAL,
            recommended REAL,
            impact REAL,
            source_url TEXT NOT NULL DEFAULT '',
            status TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            created_by TEXT NOT NULL DEFAULT '',
            device_id TEXT NOT NULL DEFAULT '',
            version INTEGER NOT NULL DEFAULT 1,
            deleted_at TEXT,
            sync_status TEXT NOT NULL DEFAULT 'local'
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_daily_impact_date
            ON daily_impact(impact_date) WHERE deleted_at IS NULL;

        CREATE TABLE IF NOT EXISTS app_settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS audit_log (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            ts TEXT NOT NULL,
            category TEXT NOT NULL,
            level TEXT NOT NULL,
            message TEXT NOT NULL,
            detail TEXT NOT NULL DEFAULT ''
        );
        """;
}
