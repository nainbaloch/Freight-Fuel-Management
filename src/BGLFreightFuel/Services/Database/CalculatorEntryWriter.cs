using System.Globalization;
using BGLFreightFuel.Services.ErrorLog;

namespace BGLFreightFuel.Services.Database;

/// <summary>Calculator Save ka input — web calculator fields ka barabar.</summary>
public class CalculatorEntry
{
    public DateOnly EffectiveDate { get; init; }
    public DateOnly OldDate { get; init; }
    public DateOnly NewDate { get; init; }
    public double OldHsd { get; init; }
    public double NewHsd { get; init; }
    public double OldFreight { get; init; }
    public double ActualFreight { get; init; }
    public double ImpactPct { get; init; } = 50;
}

public interface ICalculatorEntryWriter
{
    /// <summary>
    /// Web saveCalculatorToData ka DB port: freight row (basis ke sath) + HSD row append hota hai.
    /// Same effective date par freight row approved upsert rule (BUSINESS_RULES §19) se update
    /// hoti hai — silently duplicate nahi banta. Return: user-facing status message.
    /// </summary>
    string Save(CalculatorEntry entry);

    /// <summary>Web deleteAuditRow: freight row (basis iske sath travel karti hai) — DB me soft-delete.</summary>
    void DeleteFreight(DateOnly effectiveDate);

    /// <summary>HSD History page ka "Add today's HSD rate" (web addDailyHsd) — naya HSD row append.</summary>
    void AddManualHsd(DateOnly start, DateOnly end, double oldHsd, double newHsd);

    /// <summary>HSD History page — existing HSD row ka Edit (version+1, audit).</summary>
    void UpdateManualHsd(long id, DateOnly start, DateOnly end, double oldHsd, double newHsd);

    /// <summary>HSD History page — existing HSD row ka Delete (soft-delete, version+1, audit).</summary>
    void DeleteManualHsd(long id);

    /// <summary>Freight Rates menu — naya freight rate entry (total = market + retail, workbook M column jaisa).</summary>
    void AddFreightRate(DateOnly effectiveDate, double market, double retail, string remarks);

    /// <summary>Freight Rates menu — existing entry ka Edit (user-approved correction, version+1, audit).</summary>
    void UpdateFreightRate(long id, DateOnly effectiveDate, double market, double retail, string remarks);
}

public class CalculatorEntryWriter : ICalculatorEntryWriter
{
    private readonly IDatabaseService _database;
    private readonly IErrorLogService _errorLog;

    public CalculatorEntryWriter(IDatabaseService database, IErrorLogService errorLog)
    {
        _database = database;
        _errorLog = errorLog;
    }

    public string Save(CalculatorEntry entry)
    {
        var diff = Math.Round(entry.NewHsd - entry.OldHsd, 2, MidpointRounding.AwayFromZero);
        var pct = entry.OldHsd != 0
            ? Math.Round((entry.NewHsd - entry.OldHsd) / entry.OldHsd * 100.0, 2, MidpointRounding.AwayFromZero)
            : 0;
        var label = $"{FreightAuditReader.Fmt(entry.OldDate)} → {FreightAuditReader.Fmt(entry.NewDate)}";
        var note = $"Saved from Calculator · HSD {label} · {FormatImpact(entry.ImpactPct)}% impact";
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using var conn = _database.CreateConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();

        // 1) Freight row — same effective date par approved upsert, warna naya row append.
        int? existingId = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id FROM freight_rates WHERE deleted_at IS NULL AND effective_date = @d LIMIT 1";
            cmd.Parameters.AddWithValue("@d", entry.EffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var result = cmd.ExecuteScalar();
            if (result is long id) existingId = (int)id;
        }

        if (existingId is int updateId)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE freight_rates SET
                    total_freight = @actual,
                    remarks = @note,
                    hsd_basis_status = 'CONFIRMED',
                    hsd_basis_start = @bs, hsd_basis_end = @be,
                    hsd_basis_old_rate = @bo, hsd_basis_new_rate = @bn,
                    source_sheet = 'Calculator',
                    updated_at = @now, version = version + 1
                WHERE id = @id
                """;
            cmd.Parameters.AddWithValue("@actual", entry.ActualFreight);
            cmd.Parameters.AddWithValue("@note", note);
            cmd.Parameters.AddWithValue("@bs", entry.OldDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@be", entry.NewDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@bo", entry.OldHsd);
            cmd.Parameters.AddWithValue("@bn", entry.NewHsd);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@id", updateId);
            cmd.ExecuteNonQuery();
        }
        else
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO freight_rates
                    (effective_date, total_freight, remarks, hsd_basis_status,
                     hsd_basis_start, hsd_basis_end, hsd_basis_old_rate, hsd_basis_new_rate,
                     source_url, created_at, updated_at, source_sheet)
                VALUES
                    (@d, @actual, @note, 'CONFIRMED', @bs, @be, @bo, @bn, '', @now, @now, 'Calculator')
                """;
            cmd.Parameters.AddWithValue("@d", entry.EffectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@actual", entry.ActualFreight);
            cmd.Parameters.AddWithValue("@note", note);
            cmd.Parameters.AddWithValue("@bs", entry.OldDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@be", entry.NewDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@bo", entry.OldHsd);
            cmd.Parameters.AddWithValue("@bn", entry.NewHsd);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.ExecuteNonQuery();
        }

        // 2) HSD row — hamesha brand-new row (web: "always a brand-new row, never overwrites").
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO hsd_rates
                    (start_date, end_date, old_rate, new_rate, inc, pct, remarks, data_flag,
                     created_at, updated_at, source_sheet)
                VALUES (@s, @e, @o, @n, @inc, @pct, 'From Calculator', '', @now, @now, 'Calculator')
                """;
            cmd.Parameters.AddWithValue("@s", entry.OldDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@e", entry.NewDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@o", entry.OldHsd);
            cmd.Parameters.AddWithValue("@n", entry.NewHsd);
            cmd.Parameters.AddWithValue("@inc", diff);
            cmd.Parameters.AddWithValue("@pct", entry.OldHsd != 0 ? (entry.NewHsd - entry.OldHsd) / entry.OldHsd : 0);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        _errorLog.Info("Calculator save", $"Entry saved: effective {entry.EffectiveDate:yyyy-MM-dd}, HSD {entry.OldHsd}→{entry.NewHsd}");
        return $"Saved ✓ — Date wise Impact, Freight & HSD History me add ho gaya ({label})";
    }

    public void DeleteFreight(DateOnly effectiveDate)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        // Basis freight row ke apne columns me hai — row soft-delete hoti hai to basis bhi hat jati hai.
        cmd.CommandText = """
            UPDATE freight_rates SET deleted_at = @now, updated_at = @now, version = version + 1
            WHERE deleted_at IS NULL AND effective_date = @d
            """;
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@d", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        _errorLog.Info("Freight delete", $"Soft-deleted freight revision {effectiveDate:yyyy-MM-dd}");
    }

    public void AddManualHsd(DateOnly start, DateOnly end, double oldHsd, double newHsd)
    {
        var diff = Math.Round(newHsd - oldHsd, 2, MidpointRounding.AwayFromZero);
        var pct = oldHsd != 0 ? (newHsd - oldHsd) / oldHsd : 0;
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO hsd_rates
                (start_date, end_date, old_rate, new_rate, inc, pct, remarks, data_flag,
                 created_at, updated_at, source_sheet)
            VALUES (@s, @e, @o, @n, @inc, @pct, '', '', @now, @now, 'Manual')
            """;
        cmd.Parameters.AddWithValue("@s", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@e", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@o", oldHsd);
        cmd.Parameters.AddWithValue("@n", newHsd);
        cmd.Parameters.AddWithValue("@inc", diff);
        cmd.Parameters.AddWithValue("@pct", pct);
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
        _errorLog.Info("HSD manual add", $"HSD row added: {start:yyyy-MM-dd} → {end:yyyy-MM-dd}");
    }

    public void UpdateManualHsd(long id, DateOnly start, DateOnly end, double oldHsd, double newHsd)
    {
        var diff = Math.Round(newHsd - oldHsd, 2, MidpointRounding.AwayFromZero);
        var pct = oldHsd != 0 ? (newHsd - oldHsd) / oldHsd : 0;
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE hsd_rates SET
                    start_date = @s, end_date = @e, old_rate = @o, new_rate = @n,
                    inc = @inc, pct = @pct, updated_at = @now, version = version + 1
                WHERE id = @id AND deleted_at IS NULL
                """;
            cmd.Parameters.AddWithValue("@s", start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@e", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@o", oldHsd);
            cmd.Parameters.AddWithValue("@n", newHsd);
            cmd.Parameters.AddWithValue("@inc", diff);
            cmd.Parameters.AddWithValue("@pct", pct);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@id", id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                throw new InvalidOperationException("HSD entry nahi mili ya pehle se delete ho chuki hai.");
            }
        }

        tx.Commit();
        _errorLog.Info("HSD manual edit", $"HSD row updated: id {id} → {start:yyyy-MM-dd} → {end:yyyy-MM-dd}");
    }

    public void DeleteManualHsd(long id)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE hsd_rates SET deleted_at = @now, updated_at = @now, version = version + 1
            WHERE id = @id AND deleted_at IS NULL
            """;
        cmd.Parameters.AddWithValue("@now", now);
        cmd.Parameters.AddWithValue("@id", id);
        if (cmd.ExecuteNonQuery() == 0)
        {
            throw new InvalidOperationException("HSD entry nahi mili ya pehle se delete ho chuki hai.");
        }
        _errorLog.Info("HSD manual delete", $"HSD row soft-deleted: id {id}");
    }

    public void AddFreightRate(DateOnly effectiveDate, double market, double retail, string remarks)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();

        // Duplicate effective date reject (unique index se pehle friendly check)
        using (var chk = conn.CreateCommand())
        {
            chk.Transaction = tx;
            chk.CommandText = "SELECT COUNT(*) FROM freight_rates WHERE deleted_at IS NULL AND effective_date = @d";
            chk.Parameters.AddWithValue("@d", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (((long)chk.ExecuteScalar()!) > 0)
            {
                throw new InvalidOperationException(
                    $"{effectiveDate:dd-MMM-yyyy} par pehle se freight rate maujood hai — us entry ka Edit use karein.");
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO freight_rates
                    (effective_date, new_market, new_retail, total_freight, remarks,
                     hsd_basis_status, source_sheet, created_at, updated_at)
                VALUES (@d, @m, @r, @t, @rem, 'BASIS PENDING', 'Manual', @now, @now)
                """;
            cmd.Parameters.AddWithValue("@d", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@m", market);
            cmd.Parameters.AddWithValue("@r", retail);
            cmd.Parameters.AddWithValue("@t", market + retail); // workbook M = market + retail
            cmd.Parameters.AddWithValue("@rem", remarks ?? string.Empty);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        _errorLog.Info("Freight add", $"Freight rate added: {effectiveDate:yyyy-MM-dd} market {market} retail {retail}");
    }

    public void UpdateFreightRate(long id, DateOnly effectiveDate, double market, double retail, string remarks)
    {
        var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using var conn = _database.CreateConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();

        // Date change par duplicate check (apni row ke ilawa)
        using (var chk = conn.CreateCommand())
        {
            chk.Transaction = tx;
            chk.CommandText = "SELECT COUNT(*) FROM freight_rates WHERE deleted_at IS NULL AND effective_date = @d AND id <> @id";
            chk.Parameters.AddWithValue("@d", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            chk.Parameters.AddWithValue("@id", id);
            if (((long)chk.ExecuteScalar()!) > 0)
            {
                throw new InvalidOperationException(
                    $"{effectiveDate:dd-MMM-yyyy} par pehle se dusri entry maujood hai — wo date use nahi kar sakte.");
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE freight_rates SET
                    effective_date = @d, new_market = @m, new_retail = @r, total_freight = @t,
                    remarks = @rem, updated_at = @now, version = version + 1
                WHERE id = @id AND deleted_at IS NULL
                """;
            cmd.Parameters.AddWithValue("@d", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@m", market);
            cmd.Parameters.AddWithValue("@r", retail);
            cmd.Parameters.AddWithValue("@t", market + retail);
            cmd.Parameters.AddWithValue("@rem", remarks ?? string.Empty);
            cmd.Parameters.AddWithValue("@now", now);
            cmd.Parameters.AddWithValue("@id", id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                throw new InvalidOperationException("Entry nahi mili ya pehle se delete ho chuki hai.");
            }
        }

        tx.Commit();
        _errorLog.Info("Freight edit", $"Freight rate updated: id {id} → {effectiveDate:yyyy-MM-dd} market {market} retail {retail}");
    }

    private static string FormatImpact(double pct) =>
        pct == Math.Floor(pct) ? ((int)pct).ToString(CultureInfo.InvariantCulture) : pct.ToString("0.##", CultureInfo.InvariantCulture);
}
