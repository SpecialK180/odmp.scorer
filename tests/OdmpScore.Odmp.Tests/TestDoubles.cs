using OdmpScore.Core;

namespace OdmpScore.Odmp.Tests;

/// <summary>A clock the test moves by hand.</summary>
internal sealed class FakeClock : IClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 20, 31, 7, TimeSpan.FromHours(1));
}

/// <summary>Hands out the same id every time (the match id of a test vector).</summary>
internal sealed class FixedIds(Guid id) : IIdGenerator
{
    public Guid NewId() => id;
}

/// <summary>Hands out predictable ids: 00000000-0000-4000-8000-000000000001, …002, …</summary>
internal sealed class SequenceIds : IIdGenerator
{
    private int _next;

    public Guid NewId()
    {
        _next++;
        return new Guid($"00000000-0000-4000-8000-{_next:D12}");
    }
}
