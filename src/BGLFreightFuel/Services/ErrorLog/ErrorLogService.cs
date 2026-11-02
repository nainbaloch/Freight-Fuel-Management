using System.IO;

namespace BGLFreightFuel.Services.ErrorLog;

/// <summary>
/// error_log.txt writer. Location priority (handover rule 6.1/6.3):
/// 1) app folder ke andar visible "Logs" folder,
/// 2) agar wo writable na ho (e.g. Program Files install) to %LOCALAPPDATA%\BGLFreightFuel\Logs.
/// Hidden AppData ko primary location kabhi nahi banaya jata.
/// </summary>
public class ErrorLogService : IErrorLogService
{
    private readonly object _sync = new();
    private string _activePath;

    public string LogFilePath => _activePath;

    public ErrorLogService()
    {
        _activePath = ResolvePrimaryWritablePath();
    }

    public void Critical(string operation, Exception exception) =>
        Write("CRITICAL", operation, exception.Message, exception);

    public void Error(string operation, Exception exception) =>
        Write("ERROR", operation, exception.Message, exception);

    public void Info(string operation, string message) =>
        Write("INFO", operation, message, exception: null);

    private static string ResolvePrimaryWritablePath()
    {
        try
        {
            var primaryDir = Path.Combine(AppContext.BaseDirectory, "Logs");
            Directory.CreateDirectory(primaryDir);
            var probe = Path.Combine(primaryDir, ".write_probe");
            File.WriteAllText(probe, DateTimeOffset.Now.ToString("O"));
            File.Delete(probe);
            return Path.Combine(primaryDir, "error_log.txt");
        }
        catch (UnauthorizedAccessException)
        {
            return FallbackPath();
        }
        catch (IOException)
        {
            return FallbackPath();
        }
    }

    private static string FallbackPath()
    {
        var fallbackDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BGLFreightFuel", "Logs");
        Directory.CreateDirectory(fallbackDir);
        return Path.Combine(fallbackDir, "error_log.txt");
    }

    private void Write(string severity, string operation, string message, Exception? exception)
    {
        var entry =
            $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}\t{severity}\t{operation}\t{message}";

        if (exception is not null)
        {
            entry += Environment.NewLine + exception;
        }

        entry += Environment.NewLine + Environment.NewLine;

        lock (_sync)
        {
            try
            {
                File.AppendAllText(_activePath, entry);
            }
            catch (IOException)
            {
                TryFallbackWrite(entry);
            }
            catch (UnauthorizedAccessException)
            {
                TryFallbackWrite(entry);
            }
        }
    }

    private void TryFallbackWrite(string entry)
    {
        try
        {
            var fallback = FallbackPath();
            if (fallback != _activePath)
            {
                _activePath = fallback;
            }

            File.AppendAllText(_activePath, entry);
        }
        catch
        {
            // Logging failure ko app crash nahi karna — silent discard is the last resort.
        }
    }
}
