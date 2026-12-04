using System.Reflection;

namespace OdmpScore.Sync.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_under_test_loads()
    {
        var assembly = Assembly.Load("OdmpScore.Sync");
        Assert.Equal("OdmpScore.Sync", assembly.GetName().Name);
    }
}
