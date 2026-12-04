using System.Reflection;

namespace OdmpScore.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_under_test_loads()
    {
        var assembly = Assembly.Load("OdmpScore.Core");
        Assert.Equal("OdmpScore.Core", assembly.GetName().Name);
    }
}
