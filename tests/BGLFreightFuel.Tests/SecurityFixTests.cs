using System.Globalization;
using System.Reflection;
using System.Text;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using BGLFreightFuel.Services.Pso;
using BGLFreightFuel.ViewModels;
using FluentAssertions;
using Xunit;

namespace BGLFreightFuel.Tests;

/// <summary>
/// Security review fixes ke tests (2026-11-06):
/// FIX 1 PSO rate sanity (15% jump / far-future reject), FIX 2 CSV formula-injection guard,
/// FIX 3 host single-start source guard, FIX 4 download cap, FIX 5 safe table names.
/// </summary>
public class SecurityFixTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseService _db;

    public SecurityFixTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"bgl_sec_test_{Guid.NewGuid():N}.sqlite3");
        _db = new DatabaseService(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); }
        catch (IOException) { /* best effort */ }
    }

    private void SeedHsd(string start, string end, double oldRate, double newRate)
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO hsd_rates (start_date, end_date, old_rate, new_rate, created_at, updated_at)
            VALUES (@s, @e, @o, @n, @now, @now)
            """;
        cmd.Parameters.AddWithValue("@s", start);
        cmd.Parameters.AddWithValue("@e", end);
        cmd.Parameters.AddWithValue("@o", oldRate);
        cmd.Parameters.AddWithValue("@n", newRate);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private static long CountHsdRows(DatabaseService db)
    {
        using var conn = db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM hsd_rates";
        return (long)cmd.ExecuteScalar()!;
    }

    private static List<string> AuditErrors(DatabaseService db)
    {
        var list = new List<string>();
        using var conn = db.CreateConnection();
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT message FROM audit_log WHERE category = 'pso_sync' AND level = 'ERROR' ORDER BY ts";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetValue(0).ToString() ?? "");
        return list;
    }

    // ================= FIX 1 — PSO rate sanity =================

    [Fact]
    public void ApplyPsoRates_Saves_Normal_Rate_Within_15_Percent()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        var writer = new PsoRateWriter(_db, new FreightCalculator(), new FakeErrorLogSec());

        var today = DateOnly.FromDateTime(DateTime.Today);
        var eff = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var result = writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = today, Rate = 392.00 }, // +0.56% — normal
        });

        result.HsdRowsAdded.Should().Be(1);
        result.SkippedSanity.Should().Be(0);
        CountHsdRows(_db).Should().Be(2);
    }

    [Fact]
    public void ApplyPsoRates_Rejects_Jump_Above_15_Percent()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        var before = CountHsdRows(_db);
        var writer = new PsoRateWriter(_db, new FreightCalculator(), new FakeErrorLogSec());

        var today = DateOnly.FromDateTime(DateTime.Today);
        var result = writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = today, Rate = 470.00 }, // +20.5% — reject
        });

        result.HsdRowsAdded.Should().Be(0);
        result.SkippedSanity.Should().Be(1);
        CountHsdRows(_db).Should().Be(before, "rejected rate DB me row nahi bana sakta");
        AuditErrors(_db).Should().Contain(m => m.Contains("rate jump") && m.Contains("470"));
    }

    [Fact]
    public void ApplyPsoRates_Rejects_Far_Future_Date()
    {
        SeedHsd("2026-10-21", "2026-10-21", 389.27, 389.80);
        var before = CountHsdRows(_db);
        var writer = new PsoRateWriter(_db, new FreightCalculator(), new FakeErrorLogSec());

        var future = DateOnly.FromDateTime(DateTime.Today).AddDays(5); // > 1 din — reject
        var result = writer.ApplyPsoRates(new List<PsoRate>
        {
            new() { EffectiveFrom = future, Rate = 390.00 },
        });

        result.HsdRowsAdded.Should().Be(0);
        result.SkippedSanity.Should().Be(1);
        CountHsdRows(_db).Should().Be(before);
        AuditErrors(_db).Should().Contain(m => m.Contains("future-dated"));
    }

    // ================= FIX 2 — CSV formula injection =================

    [Fact]
    public void SanitizeTextCell_Prefixes_Formula_Chars()
    {
        DateWiseImpactViewModel.SanitizeTextCell("=1+1").Should().Be("'=1+1");
        DateWiseImpactViewModel.SanitizeTextCell("+SUM(A1)").Should().Be("'+SUM(A1)");
        DateWiseImpactViewModel.SanitizeTextCell("@cmd").Should().Be("'@cmd");
        DateWiseImpactViewModel.SanitizeTextCell("\tclip").Should().Be("'\tclip");
        DateWiseImpactViewModel.SanitizeTextCell("\rcr").Should().Be("'\rcr");
    }

    [Fact]
    public void SanitizeTextCell_Leaves_Normal_Text_And_Numbers()
    {
        DateWiseImpactViewModel.SanitizeTextCell("BASIS PENDING").Should().Be("BASIS PENDING");
        DateWiseImpactViewModel.SanitizeTextCell("-123.45").Should().Be("'-123.45",
            "sanitizer sirf TEXT columns par lagta hai; numeric columns is se guzarte hi nahi");
        DateWiseImpactViewModel.SanitizeTextCell("3,703").Should().Be("3,703");
        DateWiseImpactViewModel.SanitizeTextCell("").Should().Be("");
    }

    // ================= FIX 3 — host starts exactly once =================

    [Fact]
    public void App_Starts_Host_Exactly_Once_After_Migrations()
    {
        var root = FindRepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "BGLFreightFuel", "App.xaml.cs"));

        source.Split("await _host.StartAsync()").Should().HaveCount(2,
            "OnStartup me _host.StartAsync() sirf AIK dafa hona chahiye (double start FIX)");

        var migrationsIdx = source.IndexOf("ApplyDatabaseMigrationsSafely();", StringComparison.Ordinal);
        var startIdx = source.IndexOf("await _host.StartAsync()", StringComparison.Ordinal);
        migrationsIdx.Should().BePositive();
        startIdx.Should().BeGreaterThan(migrationsIdx, "host migrations ke BAAD start hota hai");
    }

    // ================= FIX 4 — download cap =================

    [Fact]
    public async Task ReadCappedAsync_Rejects_Response_Over_5MB()
    {
        var big = new MemoryStream(new byte[PsoScraper.MaxResponseBytes + 1]);
        var act = async () => await PsoScraper.ReadCappedAsync(big, CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*5 MB limit*");
    }

    [Fact]
    public async Task ReadCappedAsync_Accepts_Response_Within_Limit()
    {
        var ok = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 1024)));
        var text = await PsoScraper.ReadCappedAsync(ok, CancellationToken.None);
        text.Should().HaveLength(1024);
    }

    // ================= FIX 5 — safe table names =================

    [Fact]
    public void DashboardReader_Count_Rejects_Unknown_Table()
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        var count = typeof(DashboardReader).GetMethod("Count", BindingFlags.NonPublic | BindingFlags.Static)!;
        var act = () => count.Invoke(null, new object[] { conn, "sqlite_master" });
        act.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentException>();
    }

    [Fact]
    public void DashboardReader_Count_Allows_Approved_Tables()
    {
        using var conn = _db.CreateConnection();
        conn.Open();
        var count = typeof(DashboardReader).GetMethod("Count", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var table in new[] { "freight_rates", "hsd_rates", "daily_impact" })
        {
            var result = count.Invoke(null, new object[] { conn, table });
            result.Should().BeOfType<long>($"{table} allowed hai");
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BGL_Freight_Fuel_WPF", "src", "BGLFreightFuel", "App.xaml.cs")))
        {
            dir = dir.Parent;
        }
        var root = dir?.FullName;
        return root is null
            ? throw new InvalidOperationException("Repo root nahi mila — App.xaml.cs guard test ke liye")
            : Path.Combine(root, "BGL_Freight_Fuel_WPF");
    }

    private sealed class FakeErrorLogSec : IErrorLogService
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "bgl_sec_fake_error_log.txt");
        public void Critical(string operation, Exception exception) { }
        public void Error(string operation, Exception exception) { }
        public void Info(string operation, string message) { }
    }
}
