using System.Globalization;
using System.Text;

namespace OdmpScore.Storage;

/// <summary>
/// A small log in <c>logs\odmpscore-yyyyMMdd.log</c>: one file per day, the newest <see cref="KeepDays"/> files are kept, a file stops growing at
/// <see cref="MaxFileBytes"/>. Meant for what went wrong unexpectedly (crashes, errors nobody handled), not for the course of a match.
/// It never throws: a log that cannot be written must not take the program down. Never pass the token or other secrets.
/// </summary>
public sealed class FileLog
{
    /// <summary>How many daily files are kept.</summary>
    public const int KeepDays = 14;

    /// <summary>The largest size of one file; what comes after is dropped for that day.</summary>
    public const long MaxFileBytes = 5L * 1024 * 1024;

    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly string _directory;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private bool _pruned;

    /// <param name="directory">The folder of the log files.</param>
    /// <param name="now">The clock (tests pass their own).</param>
    public FileLog(string directory, Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The folder of the log files.</summary>
    public string Directory => _directory;

    /// <summary>The file entries of today go to.</summary>
    public string CurrentFile => Path.Combine(_directory, FileName(_now()));

    public void Info(string message) => Write("INFO", message, null);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    public void Fatal(string message, Exception? exception = null) => Write("FATAL", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var now = _now();
        var text = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(' ').Append(level).Append(' ').Append(message);
        if (exception is not null)
        {
            text.AppendLine().Append(exception);
        }

        text.AppendLine();
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(_directory);
                var path = Path.Combine(_directory, FileName(now));
                var info = new FileInfo(path);
                if (info.Exists && info.Length >= MaxFileBytes)
                {
                    return;
                }

                File.AppendAllText(path, text.ToString(), Utf8);
                if (!_pruned)
                {
                    _pruned = true;
                    Prune();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nowhere to write to: the entry is lost, the program goes on.
            }
        }
    }

    private void Prune()
    {
        foreach (var old in System.IO.Directory.GetFiles(_directory, "odmpscore-*.log").Order(StringComparer.Ordinal).Reverse().Skip(KeepDays))
        {
            File.Delete(old);
        }
    }

    private static string FileName(DateTimeOffset day) =>
        "odmpscore-" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";
}
