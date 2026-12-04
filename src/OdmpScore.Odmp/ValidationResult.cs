namespace OdmpScore.Odmp;

/// <summary>
/// One problem of a message: the receiver's error <see cref="Code"/> (protocol section 10), the <see cref="Path"/> of
/// the member (e.g. <c>payload.sides[1].players[0].name</c>) and a short English explanation for the operator.
/// </summary>
public sealed record ValidationIssue(string Code, string Path, string Message);

/// <summary>
/// The outcome of a check. <see cref="Issues"/> are in the order in which a receiver would meet them (protocol
/// section 9, rule 11), so <see cref="First"/> is the error a receiver answers with.
/// </summary>
public sealed class ValidationResult
{
    public ValidationResult(IEnumerable<ValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        Issues = [.. issues];
    }

    public IReadOnlyList<ValidationIssue> Issues { get; }

    public bool IsValid => Issues.Count == 0;

    public ValidationIssue? First => Issues.Count > 0 ? Issues[0] : null;
}
