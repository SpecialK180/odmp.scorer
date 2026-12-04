namespace OdmpScore.Odmp.Tests;

/// <summary>
/// Finds the protocol test vectors: the <c>examples</c> folder of the ODMP specification repository. It is looked for in the
/// environment variable <c>ODMP_EXAMPLES</c>, then in an <c>odmp/examples</c> folder next to this repository (or any folder above it).
/// Tests that need the vectors are skipped when they are not there.
/// </summary>
internal static class ExampleFiles
{
    private static readonly string? Found = FindRoot();

    /// <summary>Whether the test vectors are there (the conformance runner ends with a note if not).</summary>
    public static bool Exists => Found is not null;

    public static string Root => Found ?? throw new DirectoryNotFoundException("The ODMP examples folder was not found; set ODMP_EXAMPLES");

    public static IEnumerable<object[]> Valid() => Files("valid");

    public static IEnumerable<object[]> Accepted() => Files("accepted");

    /// <summary>The valid and accepted vectors that are matches (not <c>player.create</c>, which has no match to check).</summary>
    public static IEnumerable<object[]> ValidAndAccepted() => Valid().Concat(Accepted()).Where(f => !IsPlayerCreate((string)f[0]));

    /// <summary>Whether a vector is a <c>player.create</c> message.</summary>
    public static bool IsPlayerCreate(string relativePath) => Read(relativePath).Contains("\"player.create\"", StringComparison.Ordinal);

    public static string Read(string relativePath) => File.ReadAllText(Path.Combine(Root, relativePath));

    private static IEnumerable<object[]> Files(string folder)
    {
        var directory = Path.Combine(Root, folder);
        return Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal)
            .Select(path => new object[] { Path.GetRelativePath(Root, path).Replace('\\', '/') });
    }

    private static string? FindRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("ODMP_EXAMPLES");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && Directory.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "odmp", "examples");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
