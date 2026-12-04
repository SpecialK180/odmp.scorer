using OdmpScore.Wpf.Infrastructure;

namespace OdmpScore.Wpf.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public void A_second_copy_is_refused_and_wakes_the_first()
    {
        var name = "OdmpScoreTest." + Guid.NewGuid().ToString("N");
        using var woken = new ManualResetEventSlim();
        using var first = SingleInstance.TryAcquire(name, woken.Set);
        Assert.NotNull(first);

        // The mutex belongs to a thread; a second copy is another thread here, like another process.
        SingleInstance? second = null;
        var other = new Thread(() => second = SingleInstance.TryAcquire(name, () => { }, TimeSpan.FromMilliseconds(50)));
        other.Start();
        other.Join();

        Assert.Null(second);
        Assert.True(woken.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void After_the_first_copy_ends_a_new_one_may_start()
    {
        var name = "OdmpScoreTest." + Guid.NewGuid().ToString("N");
        SingleInstance.TryAcquire(name, () => { })!.Dispose();

        SingleInstance? again = null;
        var other = new Thread(() =>
        {
            again = SingleInstance.TryAcquire(name, () => { }, TimeSpan.FromMilliseconds(50));
            again?.Dispose();
        });
        other.Start();
        other.Join();

        Assert.NotNull(again);
    }
}
