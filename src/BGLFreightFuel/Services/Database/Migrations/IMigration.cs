namespace BGLFreightFuel.Services.Database.Migrations;

/// <summary>
/// Ek versioned schema migration. Har migration apne transaction me chalti hai —
/// fail hone par rollback ho, pehle wali migrations applied rahen.
/// </summary>
public interface IMigration
{
    int Version { get; }

    string Description { get; }

    /// <summary>Idempotent-safe SQL (multiple statements allowed).</summary>
    string UpSql { get; }
}
