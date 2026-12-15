using BGLFreightFuel.Services.Calculation;

namespace BGLFreightFuel.Services.Database;

/// <summary>Ek calendar din ka effective diesel rate aur us ka formula result.</summary>
public class DailyImpactRow
{
    public DateOnly Date { get; init; }

    /// <summary>Us din ka effective diesel rate (PKR/L) — covering HSD period ka new_rate.</summary>
    public double DieselRate { get; init; }

    /// <summary>Gap din (koi period cover nahi karta) → pichhla rate carry-forward hota hai.</summary>
    public bool IsCarryForward { get; init; }

    /// <summary>Approved calculation engine ka full result (rounded + exact dono).</summary>
    public RecommendationResult Calc { get; init; } = null!;
}

/// <summary>
/// Daily Impact page ka poora report — approved 4-part template (21/24/28-Oct-2026 reports)
/// ka data model: COMBINED DETAIL + Market/Retail panels + date-wise grid.
/// Sab calculations SAME engine (IFreightCalculator) se live hoti hain — stale stored
/// values ka masla (audit finding F-3) yahan se khatam: har render par fresh calculation.
/// </summary>
public class DailyImpactReport
{
    /// <summary>Window ka aakhri din (latest data wala) — null jab DB me HSD data hi na ho.</summary>
    public DateOnly? ReportDate { get; init; }

    /// <summary>Latest effective diesel rate (PKR/L).</summary>
    public double? LatestDiesel { get; init; }

    /// <summary>Approved window — Automation Settings B19 (21 calendar days).</summary>
    public int WindowDays { get; init; }

    public IReadOnlyList<DailyImpactRow> Rows { get; init; } = Array.Empty<DailyImpactRow>();
}

public interface IDailyImpactReader
{
    /// <param name="windowDays">Approved report window (default 21 — Automation Settings B19).</param>
    DailyImpactReport Read(int windowDays = 21);

    /// <summary>
    /// Daily Impact UI ke liye: last HSD rate ko aaj tak carry-forward karta hai
    /// (PSO ne nayi rate publish nahi ki to pichhla rate chalta rehta hai).
    /// </summary>
    DailyImpactReport ReadWithCarryForwardToToday(int windowDays = 21, DateOnly? today = null);

    /// <summary>DB me persist hui latest daily_impact row (PSO sync / import dwara likhi hui).
    /// Freight Recommendation panel workbook ke "Daily Impact" sheet ke latest row ko mirror
    /// karta hai, is liye wahan persisted values chahiye. Daily Impact PAGE apni fresh engine
    /// calculation rakhti hai (F-3: stored computed values par trust nahi).</summary>
    DailyImpactPersistedRow? ReadLatestPersisted();
}

/// <summary>daily_impact table ki ek persisted row — sirf wahi columns jo Freight Recommendation
/// panel ko chahiye (workbook Daily Impact sheet ke I/J/K columns).</summary>
public class DailyImpactPersistedRow
{
    public DateOnly Date { get; init; }
    public double DieselRate { get; init; }
    public double CalculatedRetail { get; init; }
    public double Recommended { get; init; }

    /// <summary>Impact = Current implemented freight − Recommended (Business Rules Step 6 ke mutabiq).</summary>
    public double Impact { get; init; }
}

/// <summary>
/// HSD periods se per-day effective rate series banata hai — workbook "Daily Impact" sheet
/// ke hi semantics: covering period ka new_rate = "Official effective rate"; gap din par
/// pichhla rate "Carry-forward from last PSO effective rate". Koi bhi stored computed
/// value trust nahi hoti — har din ka result engine se compute hota hai.
/// Anomalies (duplicate-source rows, invalid End dates) DB me pehle se flagged hain;
/// reader unhe chupchap fix nahi karta — invalid End (End&lt;Start) ko single-day treat karta hai.
/// </summary>
public class DailyImpactReader : IDailyImpactReader
{
    private readonly IDatabaseService _database;
    private readonly IFreightCalculator _calculator;

    public DailyImpactReader(IDatabaseService database, IFreightCalculator calculator)
    {
        _database = database;
        _calculator = calculator;
    }

    public DailyImpactReport Read(int windowDays = 21)
    {
        var periods = LoadPeriods();
        if (periods.Count == 0)
        {
            return new DailyImpactReport { WindowDays = windowDays };
        }

        var first = periods.Min(p => p.Start);
        var latest = periods.Max(p => p.End);

        var rows = new List<DailyImpactRow>();
        double? lastRate = null;
        for (var day = first; day <= latest; day = day.AddDays(1))
        {
            var rate = (double?)null;
            var official = false;
            foreach (var p in periods)
            {
                if (p.Start <= day && day <= p.End)
                {
                    rate = p.NewRate;
                    official = true;
                    break;
                }
            }

            if (!official)
            {
                rate = lastRate; // carry-forward — workbook Daily Impact column M ka hi rule
            }

            if (rate is null)
            {
                continue; // pehle HSD period se pehle ka din — koi rate nahi, row nahi
            }

            lastRate = rate;
            rows.Add(new DailyImpactRow
            {
                Date = day,
                DieselRate = rate.Value,
                IsCarryForward = !official,
                Calc = _calculator.CalculateRecommendation(rate.Value),
            });
        }

        var window = rows.Count > windowDays
            ? rows.GetRange(rows.Count - windowDays, windowDays)
            : rows;

        var last = window[^1];
        return new DailyImpactReport
        {
            ReportDate = last.Date,
            LatestDiesel = last.DieselRate,
            WindowDays = windowDays,
            Rows = window,
        };
    }

    /// <summary>
    /// Daily Impact UI ke liye: last HSD rate ko aaj tak carry-forward karta hai
    /// (PSO ne nayi rate publish nahi ki to pichhla rate chalta rehta hai).
    /// </summary>
    public virtual DailyImpactReport ReadWithCarryForwardToToday(int windowDays = 21, DateOnly? today = null)
    {
        var periods = LoadPeriods();
        if (periods.Count == 0)
        {
            return new DailyImpactReport { WindowDays = windowDays };
        }

        var first = periods.Min(p => p.Start);
        var latest = periods.Max(p => p.End);
        var todayDate = today ?? DateOnly.FromDateTime(DateTime.Today);
        var endDate = todayDate > latest ? todayDate : latest; // carry-forward last rate to today

        var rows = new List<DailyImpactRow>();
        double? lastRate = null;
        for (var day = first; day <= endDate; day = day.AddDays(1))
        {
            var rate = (double?)null;
            var official = false;
            foreach (var p in periods)
            {
                if (p.Start <= day && day <= p.End)
                {
                    rate = p.NewRate;
                    official = true;
                    break;
                }
            }

            if (!official)
            {
                rate = lastRate; // carry-forward — workbook Daily Impact column M ka hi rule
            }

            if (rate is null)
            {
                continue; // pehle HSD period se pehle ka din — koi rate nahi, row nahi
            }

            lastRate = rate;
            rows.Add(new DailyImpactRow
            {
                Date = day,
                DieselRate = rate.Value,
                IsCarryForward = !official,
                Calc = _calculator.CalculateRecommendation(rate.Value),
            });
        }

        var window = rows.Count > windowDays
            ? rows.GetRange(rows.Count - windowDays, windowDays)
            : rows;

        var last = window[^1];
        return new DailyImpactReport
        {
            ReportDate = last.Date,
            LatestDiesel = last.DieselRate,
            WindowDays = windowDays,
            Rows = window,
        };
    }

    public DailyImpactPersistedRow? ReadLatestPersisted()
    {
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT impact_date, diesel_rate, calculated_retail, recommended, impact " +
                          "FROM daily_impact WHERE deleted_at IS NULL ORDER BY impact_date DESC, id DESC LIMIT 1";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        if (!TryDate(reader.GetValue(0), out var date))
        {
            return null;
        }

        return new DailyImpactPersistedRow
        {
            Date = date,
            DieselRate = ToDouble(reader.GetValue(1)),
            CalculatedRetail = ToDouble(reader.GetValue(2)),
            Recommended = ToDouble(reader.GetValue(3)),
            Impact = ToDouble(reader.GetValue(4)),
        };
    }

    private static double ToDouble(object? value) => value switch
    {
        double d => d,
        long l => Convert.ToDouble(l),
        int i => Convert.ToDouble(i),
        decimal m => Convert.ToDouble(m),
        _ => 0d,
    };

    private List<(DateOnly Start, DateOnly End, double NewRate)> LoadPeriods()
    {
        var periods = new List<(DateOnly, DateOnly, double)>();
        using var conn = _database.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT start_date, end_date, new_rate FROM hsd_rates " +
                          "WHERE deleted_at IS NULL AND new_rate IS NOT NULL ORDER BY start_date, id";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!TryDate(reader.GetValue(0), out var start))
            {
                continue; // unparseable raw DB me preserved hai — reader skip karta hai
            }

            var end = TryDate(reader.GetValue(1), out var parsedEnd) ? parsedEnd : start;
            if (end < start)
            {
                end = start; // invalid End date (End<Start) — flagged anomaly, reader invent nahi karta
            }

            var rate = reader.GetValue(2) switch
            {
                double d => d,
                long l => Convert.ToDouble(l),
                _ => double.NaN,
            };
            if (double.IsFinite(rate) && rate > 0)
            {
                periods.Add((start, end, rate));
            }
        }

        return periods;
    }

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
