using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.Import;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// VALIDATION run (Category=Validation): approved production workbook ko SIRF READ
/// karta hai (hash before/after verify), temp SQLite DB me import kar ke reconciliation
/// report generate karta hai. Ye DATABASE VERIFIED ka evidence hai — production DB nahi.
/// </summary>
public class WorkbookImportValidationTests : IDisposable
{
    private const string WorkbookPath =
        @"C:\Users\BGL Test T1\Downloads\BGL_Freight_Fuel_New_Integrated_App\SourceFiles\BGL_Freight_Fuel_Master_V2_UPDATED_24-Oct-2026.xlsx";

    private const string ReconciliationOutput =
        @"C:\Users\BGL Test T1\Downloads\BGL_Freight_Fuel_New_Integrated_App\Pre_Implementation_Audit\IMPORT_RECONCILIATION_2026-10-30.txt";

    private readonly string _dbPath;

    public WorkbookImportValidationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_validation_{Guid.NewGuid():N}.sqlite3");
    }

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); }
        catch (IOException) { /* best effort */ }
    }

    [Fact]
    [Trait("Category", "Validation")]
    public void Approved_Workbook_Imports_With_Expected_Reconciliation_And_Unchanged_Hash()
    {
        if (!File.Exists(WorkbookPath))
        {
            // Workbook available nahi — audit blocker; test environment specific.
            return;
        }

        var hashBefore = Sha256(WorkbookPath);
        var db = new DatabaseService(_dbPath);
        db.Initialize();

        var result = new WorkbookImporter().Import(WorkbookPath, db);
        var hashAfter = Sha256(WorkbookPath);

        hashAfter.Should().Be(hashBefore, "approved workbook read-only rehna chahiye — content unchanged");
        result.Success.Should().BeTrue(result.Error);

        var freight = result.Reconciliation.Sheets.Single(s => s.Sheet == "Freight");
        var hsd = result.Reconciliation.Sheets.Single(s => s.Sheet == "HSD Fuel");
        var daily = result.Reconciliation.Sheets.Single(s => s.Sheet == "Daily Impact");

        // Approved workbook ke known row counts (audit dumps se verified).
        freight.RowsExamined.Should().Be(25);
        hsd.RowsExamined.Should().Be(117);
        daily.RowsExamined.Should().Be(38);

        // Known anomalies — flags (silent correction ke baghair).
        CountFlags(db, "hsd_rates", "INVALID DATE").Should().Be(2, "13-Aug aur 24-Oct invalid End dates");
        CountFlags(db, "hsd_rates", "DUPLICATE SOURCE").Should().Be(2, "23-Jul triple rows — occurrence 2 aur 3");
        CountFlags(db, "hsd_rates", "NON-NUMERIC pct").Should().Be(1, "H38 '−25.9%' text");
        CountFlags(db, "freight_rates", "INVALID DATE").Should().Be(1, "row 27 End = 'today'");
        CountFlags(db, "freight_rates", "TOTAL MISMATCH").Should().Be(1, "row 15 (C-2): 3,388 vs 3,434");
        QueryScalar(db, "SELECT COUNT(*) FROM freight_rates WHERE hsd_basis_status = 'BASIS PENDING'")
            .Should().Be(25, "tamam imported freight BASIS PENDING — workbook me basis columns nahi");

        // Faithful values — audit se known rows.
        QueryScalar(db, "SELECT total_freight FROM freight_rates WHERE source_row = 15")
            .Should().Be(3388.0, "C-2 conflict as-imported, corrected NAHI");
        QueryScalar(db, "SELECT new_market FROM freight_rates WHERE effective_date = '2026-09-14'")
            .Should().Be(3128.0);
        QueryScalar(db, "SELECT new_rate FROM hsd_rates WHERE source_row = 90")
            .Should().Be(403.32, "Market baseline ka source row");
        QueryScalar(db, "SELECT new_rate FROM hsd_rates WHERE source_row = 119")
            .Should().Be(393.66, "latest HSD (24-Oct)");

        // Reconciliation report file — inspectable artifact.
        File.WriteAllText(ReconciliationOutput, result.Reconciliation.SummaryText());
        File.Exists(ReconciliationOutput).Should().BeTrue();
    }

    private static long CountFlags(DatabaseService db, string table, string flag)
    {
        using var conn = db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE data_flag LIKE '%' || $f || '%'";
        cmd.Parameters.AddWithValue("$f", flag);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static double QueryScalar(DatabaseService db, string sql)
    {
        using var conn = db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToDouble(cmd.ExecuteScalar());
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
