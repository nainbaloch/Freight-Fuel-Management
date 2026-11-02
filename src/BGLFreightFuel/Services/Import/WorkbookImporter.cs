using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BGLFreightFuel.Services.Database;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

namespace BGLFreightFuel.Services.Import;

public class WorkbookImporter : IWorkbookImporter
{
    private const string FreightSheet = "Freight";
    private const string HsdSheet = "HSD Fuel";
    private const string HsdSheetAlias = "Diesel"; // 30-Oct-2026 workbook ne HSD Fuel ka naam Diesel rakha — same layout
    private const string DailySheet = "Daily Impact";

    public ImportResult Import(string workbookPath, IDatabaseService database)
    {
        var sha = Sha256(workbookPath);
        var recon = new ImportReconciliation
        {
            WorkbookPath = Path.GetFullPath(workbookPath),
            WorkbookSha256 = sha,
            StartedAt = DateTimeOffset.Now,
        };

        long runId;
        using (var setup = database.CreateConnection())
        {
            setup.Open();
            runId = InsertRun(setup, recon);
        }

        try
        {
            // Read-only usage: workbook memory me load hota hai; Save() kabhi call nahi hota.
            // Agar source me ClosedXML-incompatible metadata (e.g. picture names) ho to
            // sanitized TEMP COPY par load hota hai — source file kabhi modify nahi hoti.
            var readablePath = PrepareReadableCopy(workbookPath, recon);
            try
            {
                using var wb = new XLWorkbook(readablePath);
                using var conn = database.CreateConnection();
                conn.Open();
                using var tx = conn.BeginTransaction();

                var freightStats = ImportFreight(wb, conn, tx, recon);
                var hsdStats = ImportHsd(wb, conn, tx, recon, ResolveHsdSheetName(wb, recon));
                var dailyStats = ImportDaily(wb, conn, tx, recon);

                recon.Sheets.Add(freightStats);
                recon.Sheets.Add(hsdStats);
                recon.Sheets.Add(dailyStats);
                recon.FinishedAt = DateTimeOffset.Now;

                tx.Commit();
                FinishRun(conn, runId, "ok", recon, null);
                return new ImportResult { Success = true, Reconciliation = recon, RunId = runId };
            }
            finally
            {
                TryDelete(readablePath);
            }
        }
        catch (Exception ex)
        {
            recon.FinishedAt = DateTimeOffset.Now;
            using var conn = database.CreateConnection();
            conn.Open();
            FinishRun(conn, runId, "failed", recon, ex.Message);
            return new ImportResult { Success = false, Error = ex.Message, Reconciliation = recon, RunId = runId };
        }
    }

    private static readonly char[] InvalidDrawingNameChars = { ':', '\\', '/', '?', '*', '[', ']' };

    /// <summary>
    /// Source ki temp copy banata hai; agar us ke drawing object names me ClosedXML ke
    /// reject kiye hue characters hon to copy me unhe rename kar deta hai. Source file
    /// sirf READ hoti hai (File.Copy read-only source se); data cells untouched rehte hain.
    /// </summary>
    private static string PrepareReadableCopy(string sourcePath, ImportReconciliation recon)
    {
        var copy = Path.Combine(Path.GetTempPath(),
            $"bgl_import_copy_{Guid.NewGuid():N}{Path.GetExtension(sourcePath)}");
        File.Copy(sourcePath, copy, overwrite: false);

        int renamed = 0;
        try
        {
            using var doc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(copy, true);
            var workbookPart = doc.WorkbookPart;
            if (workbookPart is not null)
            {
                foreach (var wsPart in workbookPart.WorksheetParts)
                {
                    var drawing = wsPart.DrawingsPart;
                    if (drawing?.WorksheetDrawing is null) continue;
                    // cNvPr (drawing object name) generic taur par — SDK version independent.
                    foreach (var el in drawing.WorksheetDrawing.Descendants<DocumentFormat.OpenXml.OpenXmlElement>())
                    {
                        if (el.LocalName != "cNvPr" || el is not DocumentFormat.OpenXml.OpenXmlCompositeElement ce)
                        {
                            continue;
                        }
                        var nameAttr = ce.GetAttributes().FirstOrDefault(a => a.LocalName == "name");
                        if (!string.IsNullOrEmpty(nameAttr.Value) &&
                            nameAttr.Value.IndexOfAny(InvalidDrawingNameChars) >= 0)
                        {
                            ce.SetAttribute(new DocumentFormat.OpenXml.OpenXmlAttribute(
                                "", "name", "", $"Picture_{renamed++}_{Guid.NewGuid():N}".Substring(0, 24)));
                        }
                    }
                }
            }
        }
        catch
        {
            // Sanitization na ho sake to copy as-is try hogi — ClosedXML apna error dega.
        }

        if (renamed > 0)
        {
            recon.Notes.Add(
                $"Workbook ke {renamed} drawing object names ClosedXML-incompatible the (invalid characters) — " +
                "sanitized TEMP COPY par import hua. Source workbook untouched (SHA256 original ka verify hota hai).");
        }

        return copy;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { /* temp cleanup best-effort */ }
    }

    // ---------- Freight ----------

    private static SheetImportStats ImportFreight(XLWorkbook wb, SqliteConnection conn,
        SqliteTransaction tx, ImportReconciliation recon)
    {
        var stats = new SheetImportStats { Sheet = FreightSheet };
        var ws = wb.Worksheet(FreightSheet);
        int last = ws.LastRowUsed()?.RowNumber() ?? 2;

        for (int r = 3; r <= last; r++)
        {
            var start = ReadDate(ws.Cell(r, 3));
            if (RowIsEmpty(ws, r, 3, 14)) continue;
            stats.RowsExamined++;

            if (start.Parsed is null)
            {
                stats.Skipped++;
                var issue = $"Freight!C{r}: UNKEYABLE ROW — effective date blank/unparseable (row imported nahi hui, koi value invent nahi)";
                stats.Issues.Add(issue);
                recon.Conflicts.Add(issue);
                continue;
            }

            var end = ReadDate(ws.Cell(r, 4));
            var oldMarket = ReadNumber(ws.Cell(r, 5), "old_market");
            var incMarket = ReadNumber(ws.Cell(r, 6), "inc_market");
            var pctMarket = ReadNumber(ws.Cell(r, 7), "pct_market");
            var newMarket = ReadNumber(ws.Cell(r, 8), "new_market");
            var oldRetail = ReadNumber(ws.Cell(r, 9), "old_retail");
            var incRetail = ReadNumber(ws.Cell(r, 10), "inc_retail");
            var newRetail = ReadNumber(ws.Cell(r, 11), "new_retail");
            var pctRetail = ReadNumber(ws.Cell(r, 12), "pct_retail");
            var total = ReadNumber(ws.Cell(r, 13), "total_freight");
            var remarks = Text(ws.Cell(r, 14));

            var flags = new List<string>();
            CollectNumberIssues(stats, recon, FreightSheet, r, flags, oldMarket, incMarket, pctMarket,
                newMarket, oldRetail, incRetail, newRetail, pctRetail, total);

            if (end.Raw.Length > 0)
            {
                if (end.Parsed is null)
                    flags.Add($"INVALID DATE — End '{end.Raw}' unparseable (original preserved)");
                else if (start.Parsed is not null && end.Parsed.Value < start.Parsed.Value)
                    flags.Add($"INVALID DATE — End {end.Parsed} < Start {start.Parsed} (original preserved)");
            }

            if (newMarket.Value is not null && newRetail.Value is not null && total.Value is not null
                && Math.Abs(total.Value.Value - (newMarket.Value.Value + newRetail.Value.Value)) > 0.5)
            {
                flags.Add($"TOTAL MISMATCH — total {total.Value} ≠ new_market {newMarket.Value} + new_retail {newRetail.Value} (announcement basis? review)");
            }

            var flag = string.Join("; ", flags);
            AddConflicts(recon, FreightSheet, r, flags);
            var key = start.Parsed.Value.ToString("yyyy-MM-dd");

            var signature = Signature(end.Raw, oldMarket.Value, incMarket.Value, pctMarket.Value,
                newMarket.Value, oldRetail.Value, incRetail.Value, newRetail.Value, pctRetail.Value,
                total.Value, remarks, flag);

            using (var exists = conn.CreateCommand())
            {
                exists.Transaction = tx;
                exists.CommandText = "SELECT period_end, old_market, inc_market, pct_market, new_market, old_retail, inc_retail, new_retail, pct_retail, total_freight, remarks, data_flag FROM freight_rates WHERE effective_date = $k AND deleted_at IS NULL";
                exists.Parameters.AddWithValue("$k", key);
                using var reader = exists.ExecuteReader();
                if (reader.Read())
                {
                    var existing = Signature(reader.GetString(0), DbNullableDouble(reader, 1), DbNullableDouble(reader, 2),
                        DbNullableDouble(reader, 3), DbNullableDouble(reader, 4), DbNullableDouble(reader, 5),
                        DbNullableDouble(reader, 6), DbNullableDouble(reader, 7), DbNullableDouble(reader, 8),
                        DbNullableDouble(reader, 9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetString(11));
                    reader.Close();
                    if (existing == signature)
                    {
                        stats.Unchanged++;
                        continue;
                    }

                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE freight_rates SET period_end=$pe, old_market=$om, inc_market=$im, pct_market=$pm,
                        new_market=$nm, old_retail=$orl, inc_retail=$ir, new_retail=$nr, pct_retail=$pr,
                        total_freight=$tf, remarks=$rem, data_flag=$fl, source_sheet=$ss, source_row=$sr,
                        updated_at=$t2 WHERE effective_date=$k AND deleted_at IS NULL
                        """;
                    BindFreight(upd, key, end.Raw, oldMarket, incMarket, pctMarket, newMarket, oldRetail,
                        incRetail, newRetail, pctRetail, total, remarks, flag, r);
                    upd.ExecuteNonQuery();
                    stats.Updated++;
                }
                else
                {
                    reader.Close();
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO freight_rates (effective_date, period_end, old_market, inc_market, pct_market,
                        new_market, old_retail, inc_retail, new_retail, pct_retail, total_freight, remarks,
                        hsd_basis_status, data_flag, source_sheet, source_row, created_at, updated_at)
                        VALUES ($k, $pe, $om, $im, $pm, $nm, $orl, $ir, $nr, $pr, $tf, $rem, 'BASIS PENDING', $fl, $ss, $sr, $t, $t2)
                        """;
                    BindFreight(ins, key, end.Raw, oldMarket, incMarket, pctMarket, newMarket, oldRetail,
                        incRetail, newRetail, pctRetail, total, remarks, flag, r);
                    ins.ExecuteNonQuery();
                    stats.Inserted++;
                }
            }

            if (flags.Count > 0) stats.Flagged++;
        }

        return stats;
    }

    private static void BindFreight(SqliteCommand cmd, string key, string periodEnd,
        (double? Value, string? Issue) om, (double? Value, string? Issue) im, (double? Value, string? Issue) pm,
        (double? Value, string? Issue) nm, (double? Value, string? Issue) orl, (double? Value, string? Issue) ir,
        (double? Value, string? Issue) nr, (double? Value, string? Issue) pr, (double? Value, string? Issue) tf,
        string remarks, string flag, int sourceRow)
    {
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$pe", (object?)periodEnd ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$om", (object?)om.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$im", (object?)im.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pm", (object?)pm.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$nm", (object?)nm.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$orl", (object?)orl.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ir", (object?)ir.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$nr", (object?)nr.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pr", (object?)pr.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tf", (object?)tf.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rem", remarks);
        cmd.Parameters.AddWithValue("$fl", flag);
        cmd.Parameters.AddWithValue("$ss", FreightSheet);
        cmd.Parameters.AddWithValue("$sr", sourceRow);
        var now = DateTimeOffset.Now.ToString("O");
        cmd.Parameters.AddWithValue("$t", now);
        cmd.Parameters.AddWithValue("$t2", now);
    }

    // ---------- HSD Fuel ----------

    /// <summary>
    /// HSD history sheet "HSD Fuel" hai — 30-Oct-2026 workbook ne use "Diesel" naam diya.
    /// Identity (source_sheet) hamesha canonical "HSD Fuel" store hoti hai taake dono
    /// versions ke darmiyan idempotency qaim rahe.
    /// </summary>
    private static string ResolveHsdSheetName(XLWorkbook wb, ImportReconciliation recon)
    {
        if (wb.Worksheets.Any(w => w.Name == HsdSheet))
        {
            return HsdSheet;
        }
        if (wb.Worksheets.Any(w => w.Name == HsdSheetAlias))
        {
            recon.Notes.Add($"HSD history sheet ka naam '{HsdSheetAlias}' mila ('{HsdSheet}' ke bajaye) — canonical identity '{HsdSheet}' ke sath import hua.");
            return HsdSheetAlias;
        }
        throw new InvalidOperationException($"Workbook me HSD history sheet nahi mili ('{HsdSheet}' ya '{HsdSheetAlias}').");
    }

    private static SheetImportStats ImportHsd(XLWorkbook wb, SqliteConnection conn,
        SqliteTransaction tx, ImportReconciliation recon, string hsdSheetName)
    {
        var stats = new SheetImportStats { Sheet = HsdSheet };
        var ws = wb.Worksheet(hsdSheetName);
        int last = ws.LastRowUsed()?.RowNumber() ?? 2;

        // Pass 1: duplicate-source detection (content tuple, source order me).
        var seen = new Dictionary<string, int>();
        for (int r = 3; r <= last; r++)
        {
            if (RowIsEmpty(ws, r, 3, 9)) continue;
            var start = ReadDate(ws.Cell(r, 3));
            var end = ReadDate(ws.Cell(r, 4));
            var oldRate = ReadNumber(ws.Cell(r, 5), "old_rate");
            var newRate = ReadNumber(ws.Cell(r, 6), "new_rate");
            if (start.Parsed is null) continue;
            var key = $"{start.Raw}|{end.Raw}|{oldRate.Value?.ToString(CultureInfo.InvariantCulture) ?? ""}|{newRate.Value?.ToString(CultureInfo.InvariantCulture) ?? ""}";
            seen[key] = seen.TryGetValue(key, out var n) ? n + 1 : 1;
        }

        // Pass 2: build + upsert.
        var occurrence = new Dictionary<string, int>();
        for (int r = 3; r <= last; r++)
        {
            if (RowIsEmpty(ws, r, 3, 9)) continue;
            stats.RowsExamined++;

            var start = ReadDate(ws.Cell(r, 3));
            if (start.Parsed is null)
            {
                stats.Skipped++;
                var issue = $"{HsdSheet}!C{r}: UNKEYABLE ROW — start date blank/unparseable (row imported nahi hui)";
                stats.Issues.Add(issue);
                recon.Conflicts.Add(issue);
                continue;
            }
            var end = ReadDate(ws.Cell(r, 4));
            var oldRate = ReadNumber(ws.Cell(r, 5), "old_rate");
            var newRate = ReadNumber(ws.Cell(r, 6), "new_rate");
            var inc = ReadNumber(ws.Cell(r, 7), "inc");
            var pct = ReadNumber(ws.Cell(r, 8), "pct");
            var remarks = Text(ws.Cell(r, 9));

            var flags = new List<string>();
            CollectNumberIssues(stats, recon, HsdSheet, r, flags, oldRate, newRate, inc, pct);

            if (end.Raw.Length > 0)
            {
                if (end.Parsed is null)
                    flags.Add($"INVALID DATE — End '{end.Raw}' unparseable (original preserved)");
                else if (end.Parsed.Value < start.Parsed.Value)
                    flags.Add($"INVALID DATE — End {end.Parsed} < Start {start.Parsed} (original preserved)");
            }

            var dupKey = $"{start.Raw}|{end.Raw}|{oldRate.Value?.ToString(CultureInfo.InvariantCulture) ?? ""}|{newRate.Value?.ToString(CultureInfo.InvariantCulture) ?? ""}";
            occurrence[dupKey] = occurrence.TryGetValue(dupKey, out var n) ? n + 1 : 1;
            if (occurrence[dupKey] > 1)
                flags.Add($"DUPLICATE SOURCE (occurrence {occurrence[dupKey]} of identical start/end/old/new — row preserved, merge NAHI kiya)");

            var flag = string.Join("; ", flags);
            AddConflicts(recon, HsdSheet, r, flags);
            var signature = Signature(start.Raw, end.Raw, oldRate.Value, newRate.Value, inc.Value, pct.Value, remarks, flag);

            using (var exists = conn.CreateCommand())
            {
                exists.Transaction = tx;
                exists.CommandText = "SELECT start_date, end_date, old_rate, new_rate, inc, pct, remarks, data_flag FROM hsd_rates WHERE source_sheet = $ss AND source_row = $sr AND deleted_at IS NULL";
                exists.Parameters.AddWithValue("$ss", HsdSheet);
                exists.Parameters.AddWithValue("$sr", r);
                using var reader = exists.ExecuteReader();
                if (reader.Read())
                {
                    var existing = Signature(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                        DbNullableDouble(reader, 2), DbNullableDouble(reader, 3), DbNullableDouble(reader, 4),
                        DbNullableDouble(reader, 5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7));
                    reader.Close();
                    if (existing == signature)
                    {
                        stats.Unchanged++;
                        continue;
                    }

                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE hsd_rates SET start_date=$s, end_date=$e, old_rate=$o, new_rate=$n, inc=$i, pct=$p,
                        remarks=$rem, data_flag=$fl, updated_at=$t2 WHERE source_sheet=$ss AND source_row=$sr AND deleted_at IS NULL
                        """;
                    BindHsd(upd, start.Raw, end.Raw, oldRate, newRate, inc, pct, remarks, flag, r);
                    upd.ExecuteNonQuery();
                    stats.Updated++;
                }
                else
                {
                    reader.Close();
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, inc, pct, remarks,
                        data_flag, source_sheet, source_row, created_at, updated_at)
                        VALUES ($s, $e, $o, $n, $i, $p, $rem, $fl, $ss, $sr, $t, $t2)
                        """;
                    BindHsd(ins, start.Raw, end.Raw, oldRate, newRate, inc, pct, remarks, flag, r);
                    ins.ExecuteNonQuery();
                    stats.Inserted++;
                }
            }

            if (flags.Count > 0) stats.Flagged++;
        }

        return stats;
    }

    private static void BindHsd(SqliteCommand cmd, string start, string end,
        (double? Value, string? Issue) o, (double? Value, string? Issue) n,
        (double? Value, string? Issue) i, (double? Value, string? Issue) p,
        string remarks, string flag, int sourceRow)
    {
        cmd.Parameters.AddWithValue("$s", start);
        cmd.Parameters.AddWithValue("$e", end.Length > 0 ? end : DBNull.Value);
        cmd.Parameters.AddWithValue("$o", (object?)o.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", (object?)n.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$i", (object?)i.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$p", (object?)p.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rem", remarks);
        cmd.Parameters.AddWithValue("$fl", flag);
        cmd.Parameters.AddWithValue("$ss", HsdSheet);
        cmd.Parameters.AddWithValue("$sr", sourceRow);
        var now = DateTimeOffset.Now.ToString("O");
        cmd.Parameters.AddWithValue("$t", now);
        cmd.Parameters.AddWithValue("$t2", now);
    }

    // ---------- Daily Impact ----------

    private static SheetImportStats ImportDaily(XLWorkbook wb, SqliteConnection conn,
        SqliteTransaction tx, ImportReconciliation recon)
    {
        var stats = new SheetImportStats { Sheet = DailySheet };
        var ws = wb.Worksheet(DailySheet);
        int last = ws.LastRowUsed()?.RowNumber() ?? 1;

        for (int r = 2; r <= last; r++)
        {
            if (RowIsEmpty(ws, r, 1, 13)) continue;
            stats.RowsExamined++;

            var date = ReadDate(ws.Cell(r, 1));
            if (date.Parsed is null)
            {
                stats.Skipped++;
                var issue = $"{DailySheet}!A{r}: UNKEYABLE ROW — date blank/unparseable (row imported nahi hui)";
                stats.Issues.Add(issue);
                recon.Conflicts.Add(issue);
                continue;
            }

            var diesel = ReadNumber(ws.Cell(r, 2), "diesel_rate");
            var current = ReadNumber(ws.Cell(r, 3), "current_rate");
            var mchg = ReadNumber(ws.Cell(r, 4), "market_change_pct");
            var mimp = ReadNumber(ws.Cell(r, 5), "market_impact_pct");
            var calcM = ReadNumber(ws.Cell(r, 6), "calculated_market");
            var cum = ReadNumber(ws.Cell(r, 7), "cumulative_change_pct");
            var rimp = ReadNumber(ws.Cell(r, 8), "retail_impact_pct");
            var calcR = ReadNumber(ws.Cell(r, 9), "calculated_retail");
            var rec = ReadNumber(ws.Cell(r, 10), "recommended");
            var impact = ReadNumber(ws.Cell(r, 11), "impact");
            var source = Text(ws.Cell(r, 12));
            var status = Text(ws.Cell(r, 13));

            var flags = new List<string>();
            CollectNumberIssues(stats, recon, DailySheet, r, flags, diesel, current, mchg, mimp, calcM, cum, rimp, calcR, rec, impact);
            var flag = string.Join("; ", flags);

            var signature = Signature(date.Raw, diesel.Value, current.Value, mchg.Value, mimp.Value, calcM.Value,
                cum.Value, rimp.Value, calcR.Value, rec.Value, impact.Value, source, status, flag);

            using (var exists = conn.CreateCommand())
            {
                exists.Transaction = tx;
                exists.CommandText = "SELECT impact_date, diesel_rate, current_rate, market_change_pct, market_impact_pct, calculated_market, cumulative_change_pct, retail_impact_pct, calculated_retail, recommended, impact, source_url, status, data_flag FROM daily_impact WHERE impact_date = $k AND deleted_at IS NULL";
                exists.Parameters.AddWithValue("$k", date.Parsed.Value.ToString("yyyy-MM-dd"));
                using var reader = exists.ExecuteReader();
                if (reader.Read())
                {
                    var existing = Signature(reader.GetString(0), DbNullableDouble(reader, 1), DbNullableDouble(reader, 2),
                        DbNullableDouble(reader, 3), DbNullableDouble(reader, 4), DbNullableDouble(reader, 5),
                        DbNullableDouble(reader, 6), DbNullableDouble(reader, 7), DbNullableDouble(reader, 8),
                        DbNullableDouble(reader, 9), DbNullableDouble(reader, 10),
                        reader.IsDBNull(11) ? null : reader.GetString(11),
                        reader.IsDBNull(12) ? null : reader.GetString(12), reader.GetString(13));
                    reader.Close();
                    if (existing == signature)
                    {
                        stats.Unchanged++;
                        continue;
                    }

                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE daily_impact SET diesel_rate=$d, current_rate=$c, market_change_pct=$m1, market_impact_pct=$m2,
                        calculated_market=$cm, cumulative_change_pct=$cc, retail_impact_pct=$ri, calculated_retail=$cr,
                        recommended=$rc, impact=$im, source_url=$su, status=$st, data_flag=$fl, source_sheet=$ss, source_row=$sr,
                        updated_at=$t2 WHERE impact_date=$k AND deleted_at IS NULL
                        """;
                    BindDaily(upd, date.Raw, diesel, current, mchg, mimp, calcM, cum, rimp, calcR, rec, impact, source, status, flag, r);
                    upd.ExecuteNonQuery();
                    stats.Updated++;
                }
                else
                {
                    reader.Close();
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO daily_impact (impact_date, diesel_rate, current_rate, market_change_pct, market_impact_pct,
                        calculated_market, cumulative_change_pct, retail_impact_pct, calculated_retail, recommended, impact,
                        source_url, status, data_flag, source_sheet, source_row, created_at, updated_at)
                        VALUES ($k, $d, $c, $m1, $m2, $cm, $cc, $ri, $cr, $rc, $im, $su, $st, $fl, $ss, $sr, $t, $t2)
                        """;
                    BindDaily(ins, date.Raw, diesel, current, mchg, mimp, calcM, cum, rimp, calcR, rec, impact, source, status, flag, r);
                    ins.ExecuteNonQuery();
                    stats.Inserted++;
                }
            }

            if (flags.Count > 0) stats.Flagged++;
        }

        return stats;
    }

    private static void BindDaily(SqliteCommand cmd, string date,
        (double? Value, string? Issue) d, (double? Value, string? Issue) c,
        (double? Value, string? Issue) m1, (double? Value, string? Issue) m2,
        (double? Value, string? Issue) cm, (double? Value, string? Issue) cc,
        (double? Value, string? Issue) ri, (double? Value, string? Issue) cr,
        (double? Value, string? Issue) rc, (double? Value, string? Issue) im,
        string source, string status, string flag, int sourceRow)
    {
        cmd.Parameters.AddWithValue("$k", date);
        cmd.Parameters.AddWithValue("$d", (object?)d.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", (object?)c.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m1", (object?)m1.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m2", (object?)m2.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cm", (object?)cm.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cc", (object?)cc.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ri", (object?)ri.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cr", (object?)cr.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rc", (object?)rc.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$im", (object?)im.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$su", source);
        cmd.Parameters.AddWithValue("$st", status);
        cmd.Parameters.AddWithValue("$fl", flag);
        cmd.Parameters.AddWithValue("$ss", DailySheet);
        cmd.Parameters.AddWithValue("$sr", sourceRow);
        var now = DateTimeOffset.Now.ToString("O");
        cmd.Parameters.AddWithValue("$t", now);
        cmd.Parameters.AddWithValue("$t2", now);
    }

    // ---------- Cell readers ----------

    private static (DateOnly? Parsed, string Raw) ReadDate(IXLCell cell)
    {
        if (cell.IsEmpty()) return (null, "");
        try
        {
            switch (cell.DataType)
            {
                case XLDataType.DateTime:
                    var dt = cell.Value.GetDateTime();
                    return (DateOnly.FromDateTime(dt), dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                case XLDataType.Number:
                    var serial = cell.Value.GetNumber();
                    if (serial is > 20000 and < 80000)
                    {
                        var d = DateTime.FromOADate(serial);
                        return (DateOnly.FromDateTime(d), d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    }
                    return (null, cell.GetString().Trim());
                case XLDataType.Text:
                    var raw = cell.Value.GetText().Trim();
                    if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var p))
                        return (DateOnly.FromDateTime(p), p.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    return (null, raw);
                default:
                    return (null, cell.GetString().Trim());
            }
        }
        catch
        {
            return (null, cell.GetString().Trim());
        }
    }

    private static (double? Value, string? Issue) ReadNumber(IXLCell cell, string field)
    {
        if (cell.IsEmpty() && !cell.HasFormula) return (null, null);

        // Excel-authored file me formula ka cached value missing ho sakta hai — guess NAHI.
        if (cell.IsEmpty() && cell.HasFormula)
            return (null, $"MISSING CACHED VALUE — {field} formula ({cell.FormulaA1}) ka cached value khali hai");

        try
        {
            // RESOLVED value type use karo (cell.DataType formula cells par Blank ho sakta
            // hai jabke cached/evaluated value maujood ho — ClosedXML quirk, probe-verified).
            var v = cell.Value;
            switch (v.Type)
            {
                case XLDataType.Number:
                    return (v.GetNumber(), null);
                case XLDataType.DateTime:
                    return (v.GetDateTime().ToOADate(), null);
                case XLDataType.Error:
                    return (null, $"FORMULA ERROR {field}: {v.GetError()}");
                case XLDataType.Text:
                    var t = v.GetText().Trim();
                    // Approved no-change convention: "-" (ya en/em dash) = koi change nahi -> NULL, flag nahi.
                    if (t is "-" or "–" or "—") return (null, null);
                    if (double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                        return (d, null);
                    return (null, $"NON-NUMERIC {field}: '{t}' (original text preserved in flag)");
                case XLDataType.Boolean:
                    return (null, $"NON-NUMERIC {field}: boolean value");
                default:
                    return (null, null);
            }
        }
        catch (Exception ex)
        {
            return (null, $"UNREADABLE {field}: {ex.Message}");
        }
    }

    private static string Text(IXLCell cell)
    {
        if (cell.IsEmpty()) return "";
        try { return cell.GetString().Trim(); }
        catch { return ""; }
    }

    private static bool RowIsEmpty(IXLWorksheet ws, int row, int firstCol, int lastCol)
    {
        for (int c = firstCol; c <= lastCol; c++)
        {
            if (!ws.Cell(row, c).IsEmpty()) return false;
        }
        return true;
    }

    private static void CollectNumberIssues(SheetImportStats stats, ImportReconciliation recon,
        string sheet, int row, List<string> flags, params (double? Value, string? Issue)[] cells)
    {
        foreach (var cell in cells)
        {
            if (cell.Issue is null) continue;
            var issue = $"{sheet} row {row}: {cell.Issue}";
            flags.Add(cell.Issue);
            stats.Issues.Add(issue);
            if (!cell.Issue.StartsWith("MISSING", StringComparison.Ordinal) &&
                !cell.Issue.StartsWith("NON-NUMERIC", StringComparison.Ordinal) &&
                !cell.Issue.StartsWith("FORMULA ERROR", StringComparison.Ordinal) &&
                !cell.Issue.StartsWith("UNREADABLE", StringComparison.Ordinal))
            {
                continue;
            }
            recon.Conflicts.Add(issue);
        }
    }

    // ---------- import_runs ----------

    private static long InsertRun(SqliteConnection conn, ImportReconciliation recon)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO import_runs (started_at, workbook_path, workbook_sha256, status)
            VALUES ($s, $p, $h, 'running');
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$s", recon.StartedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$p", recon.WorkbookPath);
        cmd.Parameters.AddWithValue("$h", recon.WorkbookSha256);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static void FinishRun(SqliteConnection conn, long runId, string status,
        ImportReconciliation recon, string? error)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE import_runs SET finished_at=$f, status=$st, rows_inserted=$i, rows_updated=$u,
            rows_unchanged=$un, rows_flagged=$fl, error=$e, detail=$d WHERE id=$id
            """;
        cmd.Parameters.AddWithValue("$f", (recon.FinishedAt ?? DateTimeOffset.Now).ToString("O"));
        cmd.Parameters.AddWithValue("$st", status);
        cmd.Parameters.AddWithValue("$i", recon.Sheets.Sum(s => s.Inserted));
        cmd.Parameters.AddWithValue("$u", recon.Sheets.Sum(s => s.Updated));
        cmd.Parameters.AddWithValue("$un", recon.Sheets.Sum(s => s.Unchanged));
        cmd.Parameters.AddWithValue("$fl", recon.Sheets.Sum(s => s.Flagged));
        cmd.Parameters.AddWithValue("$e", (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(recon.Sheets.Select(s => s.ToString())));
        cmd.Parameters.AddWithValue("$id", runId);
        cmd.ExecuteNonQuery();
    }

    // ---------- helpers ----------

    private static void AddConflicts(ImportReconciliation recon, string sheet, int row, List<string> flags)
    {
        foreach (var f in flags)
        {
            if (f.StartsWith("INVALID DATE", StringComparison.Ordinal) ||
                f.StartsWith("DUPLICATE SOURCE", StringComparison.Ordinal) ||
                f.StartsWith("TOTAL MISMATCH", StringComparison.Ordinal))
            {
                recon.Conflicts.Add($"{sheet} row {row}: {f}");
            }
        }
    }

    private static double? DbNullableDouble(SqliteDataReader reader, int col) =>
        reader.IsDBNull(col) ? null : reader.GetDouble(col);

    private static string Signature(params object?[] fields) => string.Join("\x1f", fields.Select(f => f switch
    {
        null => "\0",
        double d => "R" + d.ToString("R", CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        string s => s,
        _ => f.ToString() ?? "",
    }));

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
