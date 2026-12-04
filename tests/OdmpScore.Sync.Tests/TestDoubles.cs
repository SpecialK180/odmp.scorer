namespace OdmpScore.Sync.Tests;

/// <summary>Answers fetches from a script; counts the calls.</summary>
internal sealed class FakeFetcher : ICapabilitiesFetcher
{
    private readonly Queue<CapabilitiesFetch> _answers = new();

    public int Calls { get; private set; }

    public Func<Task>? BeforeAnswer { get; set; }

    public void Enqueue(CapabilitiesFetch answer) => _answers.Enqueue(answer);

    public async Task<CapabilitiesFetch> FetchAsync(CancellationToken cancellationToken)
    {
        Calls++;
        if (BeforeAnswer is not null)
        {
            await BeforeAnswer();
        }

        cancellationToken.ThrowIfCancellationRequested();
        return _answers.Count > 0 ? _answers.Dequeue() : CapabilitiesFetch.Failure("no_answer");
    }
}

/// <summary>Keeps the cache in memory.</summary>
internal sealed class MemoryStore : ICapabilitiesStore
{
    public CachedCapabilities? Saved { get; set; }

    public int Saves { get; private set; }

    public CachedCapabilities? Load() => Saved;

    public void Save(CachedCapabilities cached)
    {
        Saved = cached;
        Saves++;
    }
}
