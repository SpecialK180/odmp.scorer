using System.Reflection;

namespace OdmpScore.Wpf.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_under_test_loads()
    {
        var assembly = Assembly.Load("ODMPScorer");
        Assert.Equal("ODMPScorer", assembly.GetName().Name);
    }
}
