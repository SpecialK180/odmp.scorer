using System.Reflection;

namespace OdmpScore.Odmp.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_under_test_loads()
    {
        var assembly = Assembly.Load("OdmpScore.Odmp");
        Assert.Equal("OdmpScore.Odmp", assembly.GetName().Name);
    }
}
