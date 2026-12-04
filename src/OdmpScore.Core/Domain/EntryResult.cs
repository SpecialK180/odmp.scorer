namespace OdmpScore.Core.Domain;

/// <summary>What became of an entry.</summary>
public enum EntryStatus
{
    /// <summary>The input was applied; <see cref="EntryResult.State"/> is the new state.</summary>
    Accepted,

    /// <summary>The sum finishes the leg; the state is unchanged until the checkout is confirmed.</summary>
    CheckoutCandidate,

    /// <summary>The input was refused; the state is unchanged and <see cref="EntryResult.Rejection"/> says why.</summary>
    Rejected,
}

/// <summary>
/// The result of an entry on a <see cref="LegState"/>. <see cref="State"/> is always usable: the new state when
/// accepted, otherwise the unchanged one.
/// </summary>
public sealed record EntryResult
{
    private EntryResult(
        EntryStatus status,
        LegState state,
        DomainError? rejection,
        DomainError? warning,
        IReadOnlyList<int> checkoutDartCounts)
    {
        Status = status;
        State = state;
        Rejection = rejection;
        Warning = warning;
        CheckoutDartCounts = checkoutDartCounts;
    }

    public EntryStatus Status { get; }

    public LegState State { get; }

    /// <summary>Why the input was refused (codes <c>entry.*</c>); only with <see cref="EntryStatus.Rejected"/>.</summary>
    public DomainError? Rejection { get; }

    /// <summary>A hint for an accepted entry, e.g. <c>entry.impossible_score</c>.</summary>
    public DomainError? Warning { get; }

    /// <summary>The dart counts (1–3) the checkout may use; only with <see cref="EntryStatus.CheckoutCandidate"/>.</summary>
    public IReadOnlyList<int> CheckoutDartCounts { get; }

    internal static EntryResult Accept(LegState state, DomainError? warning = null) =>
        new(EntryStatus.Accepted, state, null, warning, []);

    internal static EntryResult Candidate(LegState unchanged, IReadOnlyList<int> dartCounts) =>
        new(EntryStatus.CheckoutCandidate, unchanged, null, null, dartCounts);

    internal static EntryResult Reject(LegState unchanged, string code, string message) =>
        new(EntryStatus.Rejected, unchanged, new DomainError(code, message), null, []);
}
