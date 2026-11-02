using System.Globalization;

namespace BGLFreightFuel.ViewModels;

/// <summary>Web tool ke money()/pc()/fmtDate() formatters ka exact C# port.</summary>
public static class WtFmt
{
    /// <summary>Web money(): "Rs 3,703.00" — 2 decimals, thousands separator.</summary>
    public static string Money(double value) =>
        "Rs " + value.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>Web money variant bina prefix ke (numeric cells).</summary>
    public static string Num(double value) =>
        value.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>Web pc(): "+4.52%" / "-0.66%" — sign + 2 decimals + %.</summary>
    public static string Pc(double value) =>
        (value >= 0 ? "+" : "") + value.ToString("0.00", CultureInfo.InvariantCulture) + "%";

    /// <summary>Web fmtDate(): "18-Jul-26".</summary>
    public static string Date(DateOnly d) =>
        d.ToString("dd-MMM-yy", CultureInfo.InvariantCulture);

    /// <summary>Web tables raw ISO dates dikhate hain (trail/history/audit).</summary>
    public static string Iso(DateOnly d) =>
        d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
