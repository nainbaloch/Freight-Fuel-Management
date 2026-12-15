using System.Globalization;

namespace BGLFreightFuel.Services.Database;

/// <summary>HSD revision basis jo freight revision ke sath travel karti hai (web calcBasis jaisa).</summary>
public class FreightBasis
{
    public DateOnly OldDate { get; init; }
    public DateOnly NewDate { get; init; }
    public double OldHsd { get; init; }
    public double NewHsd { get; init; }

    /// <summary>Web tool parity: rounded 2dp percent (e.g. 9.6) — audit isi rounded pct se chalta hai.</summary>
    public double Pct { get; init; }

    public string Label { get; init; } = string.Empty;

    /// <summary>"Management supplied" (approved legacy map) ya "From Calculator" (saved entry).</summary>
    public string Source { get; init; } = string.Empty;
}

/// <summary>Freight revision — old combined freight chain se derive hota hai (previous row ka total).</summary>
public class FreightAuditItem
{
    /// <summary>freight_rates.id — Freight Rates page ka Edit isi se apni row target karta hai (Id=0 par duplicate-check khud ko bhi count karta tha).</summary>
    public long Id { get; init; }

    public DateOnly Date { get; init; }
    public double? OldFreight { get; init; }
    public double NewFreight { get; init; }

    /// <summary>Is revision ka naya market rate (workbook B column) — null = pichla chalta hai.</summary>
    public double? NewMarket { get; init; }

    /// <summary>Is revision ki nayi retail (workbook C column) — null = pichli chalti hai.</summary>
    public double? NewRetail { get; init; }

    public string Note { get; init; } = string.Empty;
    public FreightBasis? Basis { get; init; }
}

public class HsdHistoryItem
{
    public long Id { get; init; }
    public DateOnly Start { get; init; }
    public DateOnly End { get; init; }
    public double OldHsd { get; init; }
    public double NewHsd { get; init; }
    public double Diff { get; init; }

    /// <summary>Percent (e.g. 9.6) — display pc() web parity.</summary>
    public double Pct { get; init; }

    public string Flag { get; init; } = string.Empty;
}

/// <summary>Recommendation trail ki ek row — har HSD reading baseline ke baad.</summary>
public class TrailRow
{
    public DateOnly Date { get; init; }
    public double CurrentHsd { get; init; }
    public double ChangePct { get; init; }
    public double Recommended { get; init; }
}

/// <summary>Date wise Impact page ka poora snapshot — web tool ke freight[]/hsd[]/basis{} ka DB-backed barabar.</summary>
public class FreightAuditSnapshot
{
    public IReadOnlyList<FreightAuditItem> Freight { get; init; } = Array.Empty<FreightAuditItem>();
    public IReadOnlyList<HsdHistoryItem> Hsd { get; init; } = Array.Empty<HsdHistoryItem>();

    // Trail / KPIs
    public DateOnly? BaselineDate { get; init; }
    public double? BaselineFreight { get; init; }
    public double? BaselineHsdRef { get; init; }
    public IReadOnlyList<TrailRow> Trail { get; init; } = Array.Empty<TrailRow>();
    public double? LatestFreight { get; init; }
    public double? LatestHsd { get; init; }
    public double? RecommendedFreight { get; init; }
    public double? AdjustmentVsCurrent { get; init; }
}

public interface IFreightAuditReader
{
    /// <param name="impactPct">Formula impact % (default 50 — locked business default, 0% valid).</param>
    FreightAuditSnapshot Read(double impactPct = 50);

    /// <summary>Web lookupHsd: exact start → old HSD, exact end → new HSD; warna null (rate invent nahi hota).</summary>
    double? LookupHsd(DateOnly date);

    /// <summary>
    /// Kisi bhi date par effective diesel rate — Fuel menu (hsd_rates) se:
    /// covering period ka new_rate, warna pichhla rate carry-forward, warna null.
    /// Calculator ki dates isi se link hoti hain (user directive: jo date select karo us ka rate aa jaye).
    /// </summary>
    double? EffectiveRateOn(DateOnly date);
}

/// <summary>
/// Web tool "BGL Freight Rate Control" (approved zip) ke core.js ka DB-backed port:
/// - freight rows + chain old + basis (row basis CONFIRMED ho to wohi, warna management-supplied
///   legacy map — web ka basis{} exactly aise hi code me hai)
/// - recommendation trail: baseline = latest freight row, HSD ref = us ki basis newH warna
///   hsdAsOf(baseline date); har HSD row jo baseline ke baad end hoti hai project hoti hai:
///   recommended = baseline × (1 + changePct × impact)
/// Koi basis invent nahi hoti — missing basis → Basis Pending (BUSINESS_RULES §2/§8).
/// </summary>
public class FreightAuditReader : IFreightAuditReader
{
    /// <summary>
    /// Management-supplied legacy basis map — approved web tool core.js se as-is (provenance:
    /// "Management supplied"). Web me bhi yehi map code me hai; values invent nahi ki gayin.
    /// </summary>
    private static readonly Dictionary<string, (DateOnly OldDate, DateOnly NewDate, double OldH, double NewH)> LegacyBasis = new()
    {
        ["2026-07-19"] = (new(2026, 7, 18), new(2026, 7, 21), 323.30, 354.35),
        ["2026-07-25"] = (new(2026, 7, 22), new(2026, 7, 24), 354.35, 378.66),
        ["2026-08-03"] = (new(2026, 7, 24), new(2026, 8, 1), 378.66, 392.38),
        ["2026-08-17"] = (new(2026, 8, 1), new(2026, 8, 17), 392.38, 383.95),
        ["2026-08-23"] = (new(2026, 8, 17), new(2026, 8, 24), 383.95, 368.29),
    };

    private readonly IDatabaseService _database;

    public FreightAuditReader(IDatabaseService database)
    {
        _database = database;
    }

    public FreightAuditSnapshot Read(double impactPct = 50)
    {
        var freight = LoadFreight();
        var hsd = LoadHsd();

        // Baseline = latest freight row (web getFreightBaseline)
        FreightAuditItem? baseline = null;
        foreach (var f in freight)
        {
            if (baseline is null || f.Date > baseline.Date) baseline = f;
        }

        DateOnly? baselineDate = null;
        double? baselineFreight = null, baselineHsdRef = null, recommended = null, adjustment = null;
        var trail = new List<TrailRow>();

        if (baseline is not null)
        {
            baselineDate = baseline.Date;
            baselineFreight = baseline.NewFreight;
            baselineHsdRef = baseline.Basis?.NewHsd ?? HsdAsOf(hsd, baseline.Date);

            if (baselineHsdRef is double refH && refH > 0)
            {
                // Web computeRecommendationTrail: har HSD row jo baseline date ke BAAD end hoti hai.
                foreach (var x in hsd.Where(x => x.End > baseline!.Date).OrderBy(x => x.End))
                {
                    var changePct = (x.NewHsd - refH) / refH * 100.0;
                    var rec = baseline.NewFreight + baseline.NewFreight * (changePct * (impactPct / 100.0)) / 100.0;
                    trail.Add(new TrailRow { Date = x.End, CurrentHsd = x.NewHsd, ChangePct = changePct, Recommended = rec });
                }

                if (trail.Count > 0)
                {
                    recommended = trail[^1].Recommended;
                    adjustment = recommended - baseline.NewFreight;
                }
                else
                {
                    recommended = baseline.NewFreight;
                    adjustment = 0;
                }
            }
        }

        return new FreightAuditSnapshot
        {
            Freight = freight,
            Hsd = hsd,
            BaselineDate = baselineDate,
            BaselineFreight = baselineFreight,
            BaselineHsdRef = baselineHsdRef,
            Trail = trail,
            LatestFreight = freight.Count > 0 ? freight[^1].NewFreight : null,
            LatestHsd = hsd.Count > 0 ? hsd[^1].NewHsd : null,
            RecommendedFreight = recommended,
            AdjustmentVsCurrent = adjustment,
        };
    }

    /// <summary>Web lookupHsd ka exact port: start match → old rate, end match → new rate, warna null.</summary>
    public double? LookupHsd(DateOnly date)
    {
        using var conn = _database.CreateConnection();
        conn.Open();
        var iso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT old_rate FROM hsd_rates WHERE deleted_at IS NULL AND start_date = @d AND old_rate IS NOT NULL LIMIT 1";
            cmd.Parameters.AddWithValue("@d", iso);
            if (cmd.ExecuteScalar() is double oldRate) return oldRate;
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT new_rate FROM hsd_rates WHERE deleted_at IS NULL AND end_date = @d AND new_rate IS NOT NULL LIMIT 1";
            cmd.Parameters.AddWithValue("@d", iso);
            if (cmd.ExecuteScalar() is double newRate) return newRate;
        }

        return null;
    }

    /// <summary>
    /// Kisi bhi date par effective diesel rate (Fuel menu hsd_rates se):
    /// covering period [start..end] ka new_rate, warna pichhli period ka new_rate carry-forward,
    /// warna null (pehli period se pehle — koi rate invent nahi).
    /// </summary>
    public double? EffectiveRateOn(DateOnly date)
    {
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT start_date, end_date, new_rate FROM hsd_rates
            WHERE deleted_at IS NULL AND new_rate IS NOT NULL ORDER BY start_date, id
            """;
        double? lastRate = null;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!TryDate(r.GetValue(0), out var start)) continue;
            var end = TryDate(r.GetValue(1), out var e) ? e : start;
            if (end < start) end = start;
            if (r.GetValue(2) is not double rate || rate <= 0) continue;

            if (start <= date && date <= end)
            {
                return rate; // covering period ka new rate
            }

            if (end < date)
            {
                lastRate = rate; // gap din ke liye carry-forward candidate
            }
        }

        return lastRate;
    }

    private List<FreightAuditItem> LoadFreight()
    {
        var rows = new List<(long Id, DateOnly Date, double NewFreight, string Note, string SourceSheet,
            string BasisStatus, string? BStart, string? BEnd, double? BOld, double? BNew,
            double? NewMarket, double? NewRetail)>();
        using (var conn = _database.CreateConnection())
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT effective_date, total_freight, remarks, source_sheet,
                       hsd_basis_status, hsd_basis_start, hsd_basis_end, hsd_basis_old_rate, hsd_basis_new_rate,
                       new_market, new_retail, id
                FROM freight_rates
                WHERE deleted_at IS NULL AND total_freight IS NOT NULL
                ORDER BY effective_date, id
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!TryDate(r.GetValue(0), out var d)) continue;
                var total = r.GetValue(1) switch
                {
                    double v => v,
                    long l => Convert.ToDouble(l),
                    _ => double.NaN,
                };
                if (!double.IsFinite(total)) continue;
                rows.Add((r.GetInt64(11), d, total, r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3),
                    r.IsDBNull(4) ? "" : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetValue(5)?.ToString(),
                    r.IsDBNull(6) ? null : r.GetValue(6)?.ToString(),
                    r.IsDBNull(7) ? null : Convert.ToDouble(r.GetValue(7)),
                    r.IsDBNull(8) ? null : Convert.ToDouble(r.GetValue(8)),
                    r.IsDBNull(9) ? null : Convert.ToDouble(r.GetValue(9)),
                    r.IsDBNull(10) ? null : Convert.ToDouble(r.GetValue(10))));
            }
        }

        var items = new List<FreightAuditItem>();
        double? previousTotal = null;
        double? lastEffectiveRetail = null;
        foreach (var row in rows)
        {
            // Old combined freight = chain (previous revision ka total) — web f.old ka DB barabar.
            var basis = ResolveBasis(row);

            // Retail chain: workbook me jab retail change NAHI hota to K column "-" hota hai
            // (DB me NULL) — us revision ki EFFECTIVE retail pichli wali hai. Edit form aur
            // Revision Review dono ke liye effective value chain-fill karte hain (workbook C jaisa).
            if (row.NewRetail is double nr && nr > 0)
            {
                lastEffectiveRetail = nr;
            }

            items.Add(new FreightAuditItem
            {
                Id = row.Id,
                Date = row.Date,
                OldFreight = previousTotal,
                NewFreight = row.NewFreight,
                NewMarket = row.NewMarket,
                NewRetail = lastEffectiveRetail,
                Note = row.Note,
                Basis = basis,
            });
            previousTotal = row.NewFreight;
        }

        return items;
    }

    private static FreightBasis? ResolveBasis((long Id, DateOnly Date, double NewFreight, string Note, string SourceSheet,
        string BasisStatus, string? BStart, string? BEnd, double? BOld, double? BNew,
        double? NewMarket, double? NewRetail) row)
    {
        // 1) Row par saved/confirmed basis (Calculator saves isko likhte hain)
        if (row.BasisStatus == "CONFIRMED" && row.BStart is not null && row.BEnd is not null
            && TryDate(row.BStart, out var bs) && TryDate(row.BEnd, out var be)
            && row.BOld is double bo && row.BNew is double bn && bo > 0)
        {
            return MakeBasis(bs, be, bo, bn, row.SourceSheet == "Calculator" ? "From Calculator" : "Confirmed basis");
        }

        // 2) Management-supplied legacy basis (web tool basis{} map — approved reference)
        if (LegacyBasis.TryGetValue(row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out var legacy))
        {
            return MakeBasis(legacy.OldDate, legacy.NewDate, legacy.OldH, legacy.NewH, "Management supplied");
        }

        return null; // Basis Pending — koi basis invent nahi hoti
    }

    private static FreightBasis MakeBasis(DateOnly oldDate, DateOnly newDate, double oldH, double newH, string source) => new()
    {
        OldDate = oldDate,
        NewDate = newDate,
        OldHsd = oldH,
        NewHsd = newH,
        Pct = Math.Round((newH - oldH) / oldH * 100.0, 2, MidpointRounding.AwayFromZero),
        Label = $"{Fmt(oldDate)} → {Fmt(newDate)}",
        Source = source,
    };

    private List<HsdHistoryItem> LoadHsd()
    {
        var items = new List<HsdHistoryItem>();
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT start_date, end_date, old_rate, new_rate, inc, pct, data_flag, id
            FROM hsd_rates
            WHERE deleted_at IS NULL AND old_rate IS NOT NULL AND new_rate IS NOT NULL
            ORDER BY start_date, id
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!TryDate(r.GetValue(0), out var start)) continue;
            var end = TryDate(r.GetValue(1), out var e) ? e : start;
            if (end < start) end = start; // invalid End (End<Start) — flagged anomaly, invent nahi karte
            var oldH = Convert.ToDouble(r.GetValue(2));
            var newH = Convert.ToDouble(r.GetValue(3));
            var diff = r.GetValue(4) switch
            {
                double v => v,
                long l => Convert.ToDouble(l),
                _ => newH - oldH,
            };
            // DB pct fraction me hai → web parity percent me (2dp display pc() khud karta hai)
            var pctFraction = r.GetValue(5) switch
            {
                double v => v,
                long l => Convert.ToDouble(l),
                _ => oldH != 0 ? (newH - oldH) / oldH : 0,
            };
            items.Add(new HsdHistoryItem
            {
                Id = r.GetInt64(7),  // id column
                Start = start,
                End = end,
                OldHsd = oldH,
                NewHsd = newH,
                Diff = diff,
                Pct = pctFraction * 100.0,
                Flag = r.IsDBNull(6) ? "" : r.GetString(6),
            });
        }

        return items;
    }

    private static double? HsdAsOf(List<HsdHistoryItem> hsd, DateOnly date)
    {
        double? best = null;
        var bestEnd = DateOnly.MinValue;
        foreach (var x in hsd)
        {
            if (x.End <= date && x.End >= bestEnd)
            {
                bestEnd = x.End;
                best = x.NewHsd;
            }
        }

        return best;
    }

    internal static string Fmt(DateOnly d) =>
        d.ToString("dd-MMM-yy", CultureInfo.InvariantCulture);

    private static bool TryDate(object? value, out DateOnly date)
    {
        switch (value)
        {
            case DateTime dt:
                date = DateOnly.FromDateTime(dt);
                return true;
            case string s when DateOnly.TryParse(s, out var parsed):
                date = parsed;
                return true;
            default:
                date = default;
                return false;
        }
    }
}
