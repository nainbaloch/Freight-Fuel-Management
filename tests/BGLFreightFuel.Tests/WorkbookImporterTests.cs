using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.Import;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Step 2b importer tests — TEMPORARY generated workbooks + isolated temp SQLite DBs.
/// Approved production workbook kabhi test write-target nahi hai (read-only validation
/// test alag hai jo sirf READ karta hai).
/// </summary>
public class WorkbookImporterTests : IDisposable
{
    private readonly string _dbPath;
    private readonly string _workbookPath;
    private readonly DatabaseService _db;

    public WorkbookImporterTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_import_test_{Guid.NewGuid():N}.sqlite3");
        _workbookPath = Path.Combine(Path.GetTempPath(), $"bgl_import_test_{Guid.NewGuid():N}.xlsx");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        foreach (var p in new[] { _dbPath, _workbookPath })
        {
            try { if (File.Exists(p)) File.Delete(p); }
            catch (IOException) { /* best effort */ }
        }
    }

    // ---------- test workbook builder (approved column layout mirror) ----------

    /// <summary>Freight rows 3..; HSD rows 3..; Daily rows 2.. — same columns as approved workbook.</summary>
    private static void BuildWorkbook(string path,
        Action<IXLWorksheet>? freight = null,
        Action<IXLWorksheet>? hsd = null,
        Action<IXLWorksheet>? daily = null,
        string hsdSheetName = "HSD Fuel")
    {
        using var wb = new XLWorkbook();
        DeleteIfExists(path);
        var f = wb.AddWorksheet("Freight");
        f.Cell(2, 3).Value = "Start"; f.Cell(2, 4).Value = "End"; f.Cell(2, 5).Value = "OLD Market";
        f.Cell(2, 8).Value = "New"; f.Cell(2, 11).Value = "New Retail"; f.Cell(2, 13).Value = "Total Freight";
        f.Cell(2, 14).Value = "Remarks";
        freight?.Invoke(f);

        var h = wb.AddWorksheet(hsdSheetName);
        h.Cell(2, 3).Value = "Start"; h.Cell(2, 4).Value = "End"; h.Cell(2, 5).Value = "OLD";
        h.Cell(2, 6).Value = "NEW"; h.Cell(2, 7).Value = "INC"; h.Cell(2, 8).Value = "Percent";
        h.Cell(2, 9).Value = "Remarks";
        hsd?.Invoke(h);

        var d = wb.AddWorksheet("Daily Impact");
        d.Cell(1, 1).Value = "Date"; d.Cell(1, 2).Value = "Diesel Rs/L"; d.Cell(1, 3).Value = "Current Rate";
        d.Cell(1, 12).Value = "Source"; d.Cell(1, 13).Value = "Status";
        daily?.Invoke(d);

        wb.SaveAs(path);
    }

    private static void FreightRow(IXLWorksheet ws, int row, DateTime start, object end,
        double oldM, double incM, double pctM, double newM,
        object oldR, object incR, object newR, object pctR, double total, string remarks)
    {
        ws.Cell(row, 2).Value = "Freight";
        ws.Cell(row, 3).Value = start;
        if (end is DateTime dt) ws.Cell(row, 4).Value = dt; else ws.Cell(row, 4).Value = (string)end;
        ws.Cell(row, 5).Value = oldM; ws.Cell(row, 6).Value = incM; ws.Cell(row, 7).Value = pctM;
        ws.Cell(row, 8).Value = newM;
        if (oldR is "-") ws.Cell(row, 9).Value = "-"; else ws.Cell(row, 9).Value = Convert.ToDouble(oldR);
        if (incR is "-") ws.Cell(row, 10).Value = "-"; else ws.Cell(row, 10).Value = Convert.ToDouble(incR);
        if (newR is "-") ws.Cell(row, 11).Value = "-"; else ws.Cell(row, 11).Value = Convert.ToDouble(newR);
        if (pctR is "-") ws.Cell(row, 12).Value = "-"; else ws.Cell(row, 12).Value = Convert.ToDouble(pctR);
        ws.Cell(row, 13).Value = total;
        ws.Cell(row, 14).Value = remarks;
    }

    private static void HsdRow(IXLWorksheet ws, int row, DateTime start, object end,
        object oldRate, double newRate, object inc, object pct, string remarks = "")
    {
        ws.Cell(row, 2).Value = "HSD";
        ws.Cell(row, 3).Value = start;
        if (end is DateTime dt) ws.Cell(row, 4).Value = dt; else ws.Cell(row, 4).Value = (string)end;
        if (oldRate is "-") ws.Cell(row, 5).Value = "-"; else ws.Cell(row, 5).Value = Convert.ToDouble(oldRate);
        ws.Cell(row, 6).Value = newRate;
        if (inc is "-") ws.Cell(row, 7).Value = "-"; else ws.Cell(row, 7).Value = Convert.ToDouble(inc);
        if (pct is string s) ws.Cell(row, 8).Value = s; else ws.Cell(row, 8).Value = Convert.ToDouble(pct);
        ws.Cell(row, 9).Value = remarks;
    }

    private static void DailyRow(IXLWorksheet ws, int row, DateTime date,
        double diesel, double current, double mchg, double mimp, double calcM,
        double cum, double rimp, double calcR, double rec, double impact,
        string source, string status)
    {
        ws.Cell(row, 1).Value = date;
        ws.Cell(row, 2).Value = diesel; ws.Cell(row, 3).Value = current;
        ws.Cell(row, 4).Value = mchg; ws.Cell(row, 5).Value = mimp;
        ws.Cell(row, 6).Value = calcM; ws.Cell(row, 7).Value = cum;
        ws.Cell(row, 8).Value = rimp; ws.Cell(row, 9).Value = calcR;
        ws.Cell(row, 10).Value = rec; ws.Cell(row, 11).Value = impact;
        ws.Cell(row, 12).Value = source; ws.Cell(row, 13).Value = status;
    }

    private ImportResult Import() => new WorkbookImporter().Import(_workbookPath, _db);

    private long Scalar(string sql)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private (long n, string? flag, string? extra) QueryRow(string sql)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return (0, null, null);
        return (1,
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.FieldCount > 1 && !reader.IsDBNull(1) ? reader.GetValue(1)?.ToString() : null);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    // ---------- tests ----------

    [Fact]
    public void Successful_Import_From_Representative_Workbook()
    {
        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2024, 11, 1), new DateTime(2025, 5, 15),
                2695, 50, 0.0186, 2745, 500, 0, 500, 0, 3245, "announcement text");
            FreightRow(f, 4, new DateTime(2025, 5, 16), new DateTime(2025, 6, 22),
                2745, 105, 0.0383, 2850, 500, "-", "-", "-", 3350, "");
            FreightRow(f, 5, new DateTime(2026, 3, 4), new DateTime(2026, 3, 7),
                2874, 14, 0.0049, 2888, 500, 46, 546, 0.092, 3388, "total mismatch case");
        }, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
            HsdRow(h, 4, new DateTime(2026, 7, 23), new DateTime(2026, 7, 23), 367.21, 375.04, 7.83, 0.0213);
            HsdRow(h, 5, new DateTime(2026, 7, 23), new DateTime(2026, 7, 23), 367.21, 375.04, 7.83, 0.0213);
            HsdRow(h, 6, new DateTime(2026, 8, 13), new DateTime(2026, 8, 1), 382.25, 382.79, 0.54, 0.0014);
            HsdRow(h, 7, new DateTime(2026, 9, 14), "today", 398.04, 403.32, 5.28, 0.0133);
            HsdRow(h, 8, new DateTime(2026, 4, 11), new DateTime(2026, 4, 12), 520.35, 385.54, -134.81, "\u221225.9%");
        }, daily: d =>
        {
            DailyRow(d, 2, new DateTime(2026, 10, 21), 389.8, 3703, -0.0335, -0.0168, 3076, 0.5278, 0.2639, 632, 3708, -5, "https://psopk.com", "Official effective rate");
            DailyRow(d, 3, new DateTime(2026, 10, 22), 390.11, 3703, -0.0328, -0.0164, 3077, 0.5290, 0.2645, 632, 3709, -6, "https://psopk.com", "Carry-forward");
        });

        var result = Import();

        result.Success.Should().BeTrue(result.Error);
        result.Reconciliation.Sheets.Single(s => s.Sheet == "Freight").Inserted.Should().Be(3);
        result.Reconciliation.Sheets.Single(s => s.Sheet == "HSD Fuel").Inserted.Should().Be(6);
        result.Reconciliation.Sheets.Single(s => s.Sheet == "Daily Impact").Inserted.Should().Be(2);
        Scalar("SELECT COUNT(*) FROM import_runs WHERE status='ok'").Should().Be(1);
    }

    [Fact]
    public void Repeated_Import_Is_Idempotent()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
            HsdRow(h, 4, new DateTime(2024, 11, 16), new DateTime(2024, 11, 30), 255.14, 255.14, 0, 0);
        }, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2024, 11, 1), new DateTime(2025, 5, 15),
                2695, 50, 0.0186, 2745, 500, 0, 500, 0, 3245, "x");
        }, daily: d =>
        {
            DailyRow(d, 2, new DateTime(2026, 10, 22), 390.11, 3703, -0.0328, -0.0164, 3077, 0.5290, 0.2645, 632, 3709, -6, "s", "st");
        });

        var first = Import();
        var second = Import();

        first.Success.Should().BeTrue();
        second.Success.Should().BeTrue();
        second.Reconciliation.Sheets.Sum(s => s.Inserted).Should().Be(0);
        second.Reconciliation.Sheets.Sum(s => s.Updated).Should().Be(0);
        second.Reconciliation.Sheets.Single(s => s.Sheet == "HSD Fuel").Unchanged.Should().Be(2);
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(2, "dobara import par duplicates nahi");
        Scalar("SELECT COUNT(*) FROM freight_rates").Should().Be(1);
        Scalar("SELECT COUNT(*) FROM daily_impact").Should().Be(1);
    }

    [Fact]
    public void Duplicate_Source_Rows_Preserved_And_Flagged_Without_Merging()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2026, 7, 23), new DateTime(2026, 7, 23), 367.21, 375.04, 7.83, 0.0213);
            HsdRow(h, 4, new DateTime(2026, 7, 23), new DateTime(2026, 7, 23), 367.21, 375.04, 7.83, 0.0213);
            HsdRow(h, 5, new DateTime(2026, 7, 23), new DateTime(2026, 7, 23), 367.21, 375.04, 7.83, 0.0213);
        });

        var result = Import();

        result.Success.Should().BeTrue();
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(3, "legitimate duplicate source rows preserve hoti hain");
        QueryRow("SELECT data_flag, source_row FROM hsd_rates WHERE source_row = 3").flag.Should().NotContain("DUPLICATE");
        QueryRow("SELECT data_flag, source_row FROM hsd_rates WHERE source_row = 4").flag.Should().Contain("DUPLICATE SOURCE");
        QueryRow("SELECT data_flag, source_row FROM hsd_rates WHERE source_row = 5").flag.Should().Contain("DUPLICATE SOURCE");
    }

    [Fact]
    public void Invalid_Date_Range_Flagged_And_Original_Values_Retained()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2026, 8, 13), new DateTime(2026, 8, 1), 382.25, 382.79, 0.54, 0.0014);
        });

        var result = Import();

        result.Success.Should().BeTrue();
        var row = QueryRow("SELECT data_flag, end_date FROM hsd_rates WHERE source_row = 3");
        row.flag.Should().Contain("INVALID DATE");
        row.extra.Should().Be("2026-08-01", "original End value preserve hota hai, repair NAHI hota");
    }

    [Fact]
    public void Unparseable_Text_End_Date_Preserved_With_Flag()
    {
        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2026, 9, 14), "today",
                3048, 80, 0.0262, 3128, 575, "-", "-", "-", 3703, "announcement");
        });

        var result = Import();

        result.Success.Should().BeTrue();
        var row = QueryRow("SELECT data_flag, period_end FROM freight_rates WHERE effective_date = '2026-09-14'");
        row.flag.Should().Contain("INVALID DATE");
        row.extra.Should().Be("today", "original source text preserve hota hai");
    }

    [Fact]
    public void Basis_Pending_Remains_Pending_For_All_Imported_Freight()
    {
        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2024, 11, 1), new DateTime(2025, 5, 15),
                2695, 50, 0.0186, 2745, 500, 0, 500, 0, 3245, "x");
        });

        Import();

        var row = QueryRow("SELECT hsd_basis_status, old_market FROM freight_rates");
        row.flag.Should().Be("BASIS PENDING", "workbook me HSD basis columns nahi — infer NAHI hota");
    }

    [Fact]
    public void Total_Mismatch_Flagged_For_Review_Without_Correction()
    {
        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2026, 3, 4), new DateTime(2026, 3, 7),
                2874, 14, 0.0049, 2888, 500, 46, 546, 0.092, 3388, "announcement says 3434");
        });

        var result = Import();

        result.Success.Should().BeTrue();
        var row = QueryRow("SELECT data_flag, total_freight FROM freight_rates");
        row.flag.Should().Contain("TOTAL MISMATCH");
        result.Reconciliation.Conflicts.Should().Contain(c => c.Contains("TOTAL MISMATCH"));
        Convert.ToDouble(row.extra).Should().Be(3388, "source value as-imported hota hai — correct nahi kiya gaya");
    }

    [Fact]
    public void Non_Numeric_Percent_Flagged_With_Original_Text_Preserved()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2026, 4, 11), new DateTime(2026, 4, 12), 520.35, 385.54, -134.81, "\u221225.9%");
        });

        var result = Import();

        result.Success.Should().BeTrue();
        var row = QueryRow("SELECT data_flag, pct FROM hsd_rates");
        row.flag.Should().Contain("NON-NUMERIC pct").And.Contain("25.9%");
        row.extra.Should().BeNull("koi invented numeric value substitute nahi hoti (NULL)");
    }

    [Fact]
    public void Unkeyable_Row_Skipped_Without_Invented_Values()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
            // row 4: start blank — unkeyable
            h.Cell(4, 5).Value = 255.14;
            h.Cell(4, 6).Value = 255.14;
        });

        var result = Import();

        result.Success.Should().BeTrue();
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(1);
        result.Reconciliation.Conflicts.Should().Contain(c => c.Contains("UNKEYABLE"));
    }

    [Fact]
    public void Unusable_Formula_Value_Flagged_Not_Guessed()
    {
        // ClosedXML round-trip par "missing cached value" reproduce nahi hota (load-time
        // evaluation) — lekin FORMULA ERROR (#DIV/0!) genuinely unusable value hai:
        // importer ko flag karna chahiye, koi numeric guess nahi karna chahiye.
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
            HsdRow(h, 4, new DateTime(2024, 11, 16), new DateTime(2024, 11, 30), 255.14, 258.43, 3.29, 0.0129);
            h.Cell(5, 3).Value = new DateTime(2024, 12, 1);
            h.Cell(5, 4).Value = new DateTime(2024, 12, 15);
            h.Cell(5, 5).FormulaA1 = "=1/0";
            h.Cell(5, 6).Value = 258.43;
            h.Cell(5, 7).Value = 0;
            h.Cell(5, 8).Value = 0;
        });

        var result = Import();

        result.Success.Should().BeTrue();
        var row = QueryRow("SELECT data_flag, old_rate FROM hsd_rates WHERE source_row = 5");
        row.flag.Should().Contain("FORMULA ERROR", "unusable formula value flag hota hai");
        row.extra.Should().BeNull("error value se koi numeric guess nahi hota");
        result.Reconciliation.Conflicts.Should().Contain(c => c.Contains("FORMULA ERROR"));
    }

    [Fact]
    public void Source_Sheet_And_Row_Traceability_Recorded()
    {
        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 7, new DateTime(2024, 11, 1), new DateTime(2025, 5, 15),
                2695, 50, 0.0186, 2745, 500, 0, 500, 0, 3245, "x");
        }, hsd: h =>
        {
            HsdRow(h, 42, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
        }, daily: d =>
        {
            DailyRow(d, 5, new DateTime(2026, 10, 22), 390.11, 3703, -0.0328, -0.0164, 3077, 0.5290, 0.2645, 632, 3709, -6, "s", "st");
        });

        Import();

        QueryRow("SELECT source_sheet, source_row FROM freight_rates").extra.Should().Be("7");
        QueryRow("SELECT source_sheet, source_row FROM hsd_rates").extra.Should().Be("42");
        QueryRow("SELECT source_sheet, source_row FROM daily_impact").extra.Should().Be("5");
        QueryRow("SELECT source_sheet FROM freight_rates").flag.Should().Be("Freight");
        QueryRow("SELECT source_sheet FROM hsd_rates").flag.Should().Be("HSD Fuel");
        QueryRow("SELECT source_sheet FROM daily_impact").flag.Should().Be("Daily Impact");
    }

    [Fact]
    public void Failed_Import_Rolls_Back_And_Records_Failure_Status()
    {
        // Mid-transaction failure injection: trigger jab total_freight bohat bara ho.
        using (var conn = _db.CreateConnection())
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TRIGGER fail_test BEFORE INSERT ON freight_rates
                WHEN NEW.total_freight > 1000000
                BEGIN SELECT RAISE(ABORT, 'test-injected failure'); END;
                """;
            cmd.ExecuteNonQuery();
        }

        BuildWorkbook(_workbookPath, freight: f =>
        {
            FreightRow(f, 3, new DateTime(2024, 11, 1), new DateTime(2025, 5, 15),
                2695, 50, 0.0186, 2745, 500, 0, 500, 0, 3245, "fine");
            FreightRow(f, 4, new DateTime(2025, 5, 16), new DateTime(2025, 6, 22),
                2745, 105, 0.0383, 2850, 500, "-", "-", "-", 2000000, "triggers abort");
        });

        var result = Import();

        result.Success.Should().BeFalse("mid-transaction failure rollback hona chahiye");
        result.Error.Should().Contain("test-injected failure");
        Scalar("SELECT COUNT(*) FROM freight_rates").Should().Be(0, "partial commit nahi hona chahiye");
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(0);
        var status = QueryRow("SELECT status, error FROM import_runs ORDER BY id DESC LIMIT 1");
        status.flag.Should().Be("failed", "clearly recorded failure status");
        status.extra.Should().Contain("test-injected failure");
    }

    [Fact]
    public void Diesel_Sheet_Alias_Imports_With_Canonical_Identity_And_Stays_Idempotent()
    {
        // Version 1: classic "HSD Fuel" sheet (2 rows)
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2026, 10, 23), new DateTime(2026, 10, 23), 390.11, 391.75, 1.64, 0.0042);
            HsdRow(h, 4, new DateTime(2026, 10, 24), new DateTime(2026, 10, 24), 391.75, 393.66, 1.91, 0.0049);
        });
        var first = Import();
        first.Success.Should().BeTrue();

        // Version 2 (30-Oct style): sheet renamed to "Diesel", same rows + 1 new — identity canonical rehni chahiye
        BuildWorkbook(_workbookPath, hsdSheetName: "Diesel", hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2026, 10, 23), new DateTime(2026, 10, 23), 390.11, 391.75, 1.64, 0.0042);
            HsdRow(h, 4, new DateTime(2026, 10, 24), new DateTime(2026, 10, 24), 391.75, 393.66, 1.91, 0.0049);
            HsdRow(h, 5, new DateTime(2026, 10, 30), new DateTime(2026, 10, 30), 398.07, 399.82, 1.75, 0.0044);
        });
        var second = Import();

        second.Success.Should().BeTrue(second.Error);
        var hsdStats = second.Reconciliation.Sheets.Single(s => s.Sheet == "HSD Fuel");
        hsdStats.Unchanged.Should().Be(2, "purani rows same identity par unchanged rahin");
        hsdStats.Inserted.Should().Be(1, "sirf nayi row add hui");
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(3);
        QueryRow("SELECT DISTINCT source_sheet FROM hsd_rates").flag.Should().Be("HSD Fuel",
            "canonical identity — 'Diesel' alias se duplicates nahi bante");
    }

    [Fact]
    public void Source_Row_Change_Updates_Existing_Imported_Row()
    {
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 255.14, 3.85, 0.0153);
        });
        Import();

        // Source row 3 ki value badal di gayi (workbook edit) — re-import par update+flag hona chahiye.
        BuildWorkbook(_workbookPath, hsd: h =>
        {
            HsdRow(h, 3, new DateTime(2024, 11, 1), new DateTime(2024, 11, 15), 251.29, 256.14, 4.85, 0.0193);
        });
        var second = Import();

        second.Success.Should().BeTrue(second.Error);
        second.Reconciliation.Sheets.Single(s => s.Sheet == "HSD Fuel").Updated.Should().Be(1);
        Scalar("SELECT COUNT(*) FROM hsd_rates").Should().Be(1, "identity (source_sheet, source_row) — duplicate nahi banta");
    }
}
