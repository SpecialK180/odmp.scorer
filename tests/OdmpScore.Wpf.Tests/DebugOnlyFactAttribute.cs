namespace OdmpScore.Wpf.Tests;

/// <summary>
/// A fact that runs in Debug builds only: plain http to localhost (the fake receiver) is allowed in Debug only
/// (<c>AppServices.AllowInsecureLocalhost</c>), so these tests cannot connect in Release.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class DebugOnlyFactAttribute : FactAttribute
{
#if !DEBUG
    public DebugOnlyFactAttribute() => Skip = "Needs plain http to localhost, which is allowed in Debug builds only.";
#endif
}
