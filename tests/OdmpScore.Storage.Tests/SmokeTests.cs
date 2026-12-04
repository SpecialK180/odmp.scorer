using System.Reflection;

namespace OdmpScore.Storage.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_under_test_loads()
    {
        var assembly = Assembly.Load("OdmpScore.Storage");
        Assert.Equal("OdmpScore.Storage", assembly.GetName().Name);
    }
}
