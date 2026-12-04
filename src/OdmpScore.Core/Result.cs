using System.Diagnostics.CodeAnalysis;

namespace OdmpScore.Core;

/// <summary>
/// A domain rule violation. <see cref="Code"/> is stable and machine-readable (e.g. <c>game.start_score</c>);
/// the UI maps it to a text of the interface language. <see cref="Message"/> is a short English explanation for developers and logs.
/// </summary>
public sealed record DomainError(string Code, string Message);

/// <summary>Either a value or a <see cref="DomainError"/>; domain violations are values, not exceptions.</summary>
public readonly struct Result<T>
    where T : class
{
    private readonly T? _value;
    private readonly DomainError? _error;

    private Result(T? value, DomainError? error)
    {
        _value = value;
        _error = error;
    }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => _value is not null;

    public T? Value => _value;

    public DomainError? Error => _error;

    public static Result<T> Success(T value) => new(value, null);

    public static Result<T> Fail(string code, string message) => new(null, new DomainError(code, message));
}
