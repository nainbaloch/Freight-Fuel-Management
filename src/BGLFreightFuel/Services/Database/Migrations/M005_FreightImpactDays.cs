namespace BGLFreightFuel.Services.Database.Migrations;

/// <summary>
/// M005 — Freight Impact menu ke rozana manual entries (Date + Ton + Trips).
/// Ek date = ek entry (unique partial index). Soft-delete + common columns
/// handover §3.2 ke mutabiq. Ye table sirf Freight Impact ke manual tonnage
/// entries ke liye hai — Excel import ka data yahan NAHI aata.
/// </summary>
public class M005_FreightImpactDays : IMigration
{
    public int Version => 5;

    public string Description => "Freight Impact manual daily entries (date, tons, trips)";

    public string UpSql => """
        CREATE TABLE IF NOT EXISTS freight_impact_days (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            entry_date TEXT NOT NULL,
            tons REAL NOT NULL,
            trips INTEGER,
            note TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            created_by TEXT NOT NULL DEFAULT '',
            device_id TEXT NOT NULL DEFAULT '',
            version INTEGER NOT NULL DEFAULT 1,
            deleted_at TEXT,
            sync_status TEXT NOT NULL DEFAULT 'local'
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_freight_impact_days_date
            ON freight_impact_days(entry_date) WHERE deleted_at IS NULL;
        """;
}
