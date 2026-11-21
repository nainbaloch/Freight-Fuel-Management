using System.Globalization;
using BGLFreightFuel.Services.Calculation;
using BGLFreightFuel.Services.Database;
using BGLFreightFuel.Services.ErrorLog;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

namespace BGLFreightFuel.Services.Pso;

/// <summary>
/// PSO auto-sync background service — Python app ke verified behavior jaisa:
/// app startup (thori der baad) + har 2 ghante psopk.com archive check → naya rate
/// ho to append-only save (backdated/mismatch reject). Failure app ko KABHI crash nahi
/// karti — error_log.txt + audit_log me record (handover §6.3 rule).
/// </summary>
public class PsoSyncService : BackgroundService
{
    private readonly IPsoScraper _scraper;
    private readonly IPsoRateWriter _writer;
    private readonly IErrorLogService _errorLog;
    private readonly IDatabaseService _database;

    /// <summary>Timer sync aur SYNC NOW button ek sath na chalen — append-only writer double-entry na likhe.</summary>
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(2);

    public PsoSyncService(IPsoScraper scraper, IPsoRateWriter writer, IErrorLogService errorLog, IDatabaseService database)
    {
        _scraper = scraper;
        _writer = writer;
        _errorLog = errorLog;
        _database = database;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Migrations + UI load pehle mukammal ho jayen.
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            await RunSyncSafe(stoppingToken);
        }
        while (await WaitNextTickSafe(timer, stoppingToken));
    }

    /// <summary>Dashboard SYNC NOW button — background timer ka intezar kiye baghair turant sync.
    /// Return: insani summary ("OK — ..." / "FAIL — ..." / skip wajah).</summary>
    public async Task<string> SyncNowAsync()
    {
        var summary = await RunSyncCoreAsync(CancellationToken.None);
        return summary ?? "Sync skipped";
    }

    private static async Task<bool> WaitNextTickSafe(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RunSyncSafe(CancellationToken ct)
    {
        await RunSyncCoreAsync(ct);
    }

    private async Task<string?> RunSyncCoreAsync(CancellationToken ct)
    {
        await _syncGate.WaitAsync(ct);
        try
        {
            var rates = await _scraper.FetchHsdRatesAsync(ct);
            if (rates.Count == 0)
            {
                _errorLog.Info("PSO auto-sync", "PSO page reachable magar koi verified rate parse nahi hua — DB untouched");
                return "PSO page reachable magar koi verified rate parse nahi hua — DB untouched";
            }

            // DB operations background thread par — ok (Microsoft.Data.Sqlite thread-safe per connection).
            var result = await Task.Run(() => _writer.ApplyPsoRates(rates), ct);
            var summary = $"OK — {result.HsdRowsAdded} HSD rows added, {result.DailyRowsAppended} daily appended, " +
                $"{result.SkippedBackdated} backdated skipped, {result.SkippedMismatch} mismatch skipped; " +
                $"latest {result.LatestEffectiveDate} = {result.LatestRate}";
            _errorLog.Info("PSO auto-sync", summary);
            WriteHeartbeat("OK: " + summary);
            return summary;
        }
        catch (OperationCanceledException)
        {
            // shutdown — ignore
            return null;
        }
        catch (Exception ex)
        {
            _errorLog.Error("PSO auto-sync", ex);
            WriteHeartbeat("FAIL: " + ex.Message);
            return "FAIL — " + ex.Message;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>System Doctor ka heartbeat: pso_last_sync_at/result app_settings me — background service
    /// zinda hai ya nahi, ye monitoring isi se check karti hai.</summary>
    private void WriteHeartbeat(string result)
    {
        try
        {
            using var conn = _database.CreateConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value) VALUES ('pso_last_sync_at', @at)
                ON CONFLICT(key) DO UPDATE SET value = @at;
                INSERT INTO app_settings (key, value) VALUES ('pso_last_sync_result', @res)
                ON CONFLICT(key) DO UPDATE SET value = @res;
                """;
            cmd.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@res", result.Length > 400 ? result[..400] : result);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _errorLog.Error("PSO heartbeat", ex);
        }
    }
}
