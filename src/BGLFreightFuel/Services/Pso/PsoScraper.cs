using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace BGLFreightFuel.Services.Pso;

/// <summary>PSO archive se parse hua ek official diesel rate.</summary>
public class PsoRate
{
    public DateOnly EffectiveFrom { get; init; }
    public double Rate { get; init; }
}

public interface IPsoScraper
{
    /// <summary>PSO POL Archive (HI-CETANE DIESEL EURO 5) se (effective date → rate) pairs.</summary>
    Task<List<PsoRate>> FetchHsdRatesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Python app ke fetch_pso_hsd_rates() ka exact C# port (bgl_app.py:458):
/// GET psopk.com/fuel-prices/pol/archives → HTML se text → "Effective From: <date>" blocks
/// → har block me "HI-CETANE DIESEL EURO 5 Rs. <rate>/Ltr" → rate valid 100..1000 →
/// same date par aakhri value jeet kar sorted list. Koi rate invent nahi hota.
/// </summary>
public partial class PsoScraper : IPsoScraper
{
    public const string PsoUrl = "https://psopk.com/fuel-prices/pol/archives";

    /// <summary>Security cap: is se bara download reject hota hai (DoS / memory guard).</summary>
    public const int MaxResponseBytes = 5 * 1024 * 1024;

    /// <summary>Security: downloaded HTML par har regex ka match timeout.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 BGL-Freight-Monitor/1.3");
        return client;
    }

    [GeneratedRegex(@"Effective\s*From:\s*([A-Za-z]{3,9}\s+\d{1,2},\s+\d{4}|\d{1,2}-[A-Za-z]{3}-\d{2,4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 2000)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"HI-CETANE\s+DIESEL\s+EURO\s*5\s*Rs\.?\s*([0-9]+(?:\.[0-9]+)?)\s*/?Ltr", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, 2000)]
    private static partial Regex DieselPattern();

    private static readonly string[] DateFormats =
    {
        "MMMM dd, yyyy", // %B %d, %Y
        "MMM dd, yyyy",  // %b %d, %Y
        "dd-MMM-yyyy",   // %d-%b-%Y
        "dd-MMM-yy",     // %d-%b-%y
    };

    public async Task<List<PsoRate>> FetchHsdRatesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Client.GetAsync(PsoUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var html = await ReadCappedAsync(stream, cancellationToken);
        return ExtractRates(html);
    }

    /// <summary>Security: response cap ke saath parhta hai — limit se bara ho to clear exception (error log handle karta hai).</summary>
    internal static async Task<string> ReadCappedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int n;
        while ((n = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += n;
            if (total > MaxResponseBytes)
            {
                throw new InvalidOperationException(
                    $"PSO response exceeds {MaxResponseBytes / (1024 * 1024)} MB limit ({total} bytes) — rejected");
            }

            buffer.Write(chunk, 0, n);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>HTML → parsed rates. Testable pure function — network se alag.</summary>
    internal static List<PsoRate> ExtractRates(string html)
    {
        var text = HtmlToText(html);

        var found = new Dictionary<DateOnly, double>();
        var starts = DatePattern().Matches(text);
        for (var i = 0; i < starts.Count; i++)
        {
            var blockEnd = i + 1 < starts.Count
                ? starts[i + 1].Index
                : Math.Min(text.Length, starts[i].Index + starts[i].Length + 4000);
            var block = text[(starts[i].Index + starts[i].Length)..blockEnd];

            var dieselMatch = DieselPattern().Match(block);
            if (!dieselMatch.Success)
            {
                continue;
            }

            if (!TryParseDate(starts[i].Groups[1].Value, out var effective))
            {
                continue; // unrecognized date — block skip (Python raise karta hai, hum skip+log-safe)
            }

            var rate = double.Parse(dieselMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            if (rate is < 100 or > 1000)
            {
                continue; // Python validation: 100 <= rate <= 1000
            }

            found[effective] = rate; // same date par aakhri value jeet (Python dict semantics)
        }

        return found
            .OrderBy(kv => kv.Key)
            .Select(kv => new PsoRate { EffectiveFrom = kv.Key, Rate = kv.Value })
            .ToList();
    }

    /// <summary>BeautifulSoup get_text ka barabar: tags → newline, entities decode, whitespace collapse.</summary>
    internal static string HtmlToText(string html)
    {
        var noScripts = Regex.Replace(html, "<script[^>]*>.*?</script>|<style[^>]*>.*?</style>",
            " ", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
        var withBreaks = Regex.Replace(noScripts, "<[^>]+>", "\n", RegexOptions.None, RegexTimeout);
        var decoded = WebUtility.HtmlDecode(withBreaks);
        return Regex.Replace(decoded, "[ \t\r\f]+", " ", RegexOptions.None, RegexTimeout);
    }

    private static bool TryParseDate(string value, out DateOnly date)
    {
        var cleaned = Regex.Replace(value.Trim(), @"\s+", " ", RegexOptions.None, RegexTimeout);
        foreach (var format in DateFormats)
        {
            if (DateTime.TryParseExact(cleaned, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                date = DateOnly.FromDateTime(parsed);
                return true;
            }
        }

        date = default;
        return false;
    }
}
