namespace OdmpScore.Storage.Tests;

public sealed class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "odmpscore-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void An_error_is_written_with_its_exception_to_the_file_of_the_day()
    {
        var day = new DateTimeOffset(2026, 12, 4, 20, 15, 0, TimeSpan.FromHours(1));
        var log = new FileLog(_dir, () => day);

        log.Error("Something failed.", new InvalidOperationException("broken"));

        var text = File.ReadAllText(Path.Combine(_dir, "odmpscore-20261204.log"));
        Assert.Contains("ERROR Something failed.", text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: broken", text, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_dir, "odmpscore-20261204.log"), log.CurrentFile);
    }

    [Fact]
    public void Only_the_newest_files_are_kept()
    {
        Directory.CreateDirectory(_dir);
        for (var n = 1; n <= FileLog.KeepDays + 5; n++)
        {
            File.WriteAllText(Path.Combine(_dir, $"odmpscore-202501{n:D2}.log"), "old");
        }

        new FileLog(_dir, () => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).Info("start");

        var left = Directory.GetFiles(_dir, "odmpscore-*.log");
        Assert.Equal(FileLog.KeepDays, left.Length);
        Assert.Contains(left, f => f.EndsWith("odmpscore-20260101.log", StringComparison.Ordinal));
    }

    [Fact]
    public void A_log_that_cannot_be_written_does_not_throw()
    {
        Directory.CreateDirectory(_dir);
        var blocked = Path.Combine(_dir, "file-not-folder");
        File.WriteAllText(blocked, "x");

        new FileLog(blocked).Fatal("lost", new InvalidOperationException());
    }
}
