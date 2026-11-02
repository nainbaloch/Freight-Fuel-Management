namespace BGLFreightFuel.Services.Database.Migrations;

/// <summary>
/// M004 — PSO auto-sync integrity (live test se seekha gaya masla: do app instances
/// ek sath chalein to PSO row duplicate ho sakti thi). Additive + idempotent:
/// 1. Duplicate PSO rows (same start_date, same new_rate) me se sirf pehli rakhta hai
///    (pehli sync ka correct append; dusri instance ka race-duplicate hatata hai)
/// 2. Partial UNIQUE index: source_sheet='PSO' par start_date unique — dobara kabhi
///    duplicate PSO row nahi ban sakti (race bhi safe).
/// Approved workbook rows (source_sheet='HSD Fuel'/'Diesel') is se mukammal mukt hain.
/// </summary>
public class M004_PsoSyncIntegrity : IMigration
{
    public int Version => 4;

    public string Description => "PSO sync integrity: dedupe duplicate PSO rows + unique index on PSO start_date";

    public string UpSql => """
        DELETE FROM hsd_rates
        WHERE deleted_at IS NULL AND source_sheet = 'PSO'
          AND id NOT IN (
              SELECT MIN(id) FROM hsd_rates
              WHERE deleted_at IS NULL AND source_sheet = 'PSO'
              GROUP BY start_date, new_rate
          );

        CREATE UNIQUE INDEX IF NOT EXISTS ux_hsd_rates_pso_start
            ON hsd_rates(start_date)
            WHERE deleted_at IS NULL AND source_sheet = 'PSO';
        """;
}
