namespace BGLFreightFuel.Services.ErrorLog;

/// <summary>
/// Global error logging — handover rule 6.3: har crash/runtime error
/// visible error_log.txt me jaye, silently fail na ho.
/// </summary>
public interface IErrorLogService
{
    /// <summary>Active log file ka full path (UI me dikhane ke liye).</summary>
    string LogFilePath { get; }

    void Critical(string operation, Exception exception);

    void Error(string operation, Exception exception);

    void Info(string operation, string message);
}
