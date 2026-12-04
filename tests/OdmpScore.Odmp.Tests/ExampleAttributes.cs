namespace OdmpScore.Odmp.Tests;

/// <summary>A fact that is skipped when the ODMP test vectors (see <see cref="ExampleFiles"/>) are not available.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ExampleFactAttribute : FactAttribute
{
    public ExampleFactAttribute()
    {
        if (!ExampleFiles.Exists)
        {
            Skip = "ODMP test vectors not found (set ODMP_EXAMPLES or clone the specification next to this repository).";
        }
    }
}

/// <summary>A theory that is skipped when the ODMP test vectors (see <see cref="ExampleFiles"/>) are not available.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ExampleTheoryAttribute : TheoryAttribute
{
    public ExampleTheoryAttribute()
    {
        if (!ExampleFiles.Exists)
        {
            Skip = "ODMP test vectors not found (set ODMP_EXAMPLES or clone the specification next to this repository).";
        }
    }
}
