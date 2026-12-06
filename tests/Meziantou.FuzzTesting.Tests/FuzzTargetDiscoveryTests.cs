using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzTargetDiscoveryTests
{
    private static readonly System.Reflection.Assembly Assembly = typeof(FuzzTargetDiscoveryTests).Assembly;

    [Fact]
    public void Discover_FindsAllTargets()
    {
        var targets = FuzzTargetDiscovery.Discover(Assembly);
        Assert.Contains(targets, t => t.FullName == "Meziantou.FuzzTesting.Tests.InvokerTargets.Span");
        Assert.Contains(targets, t => t.Name == "CustomName" && t.Method.Name == "PrivateTarget");
        Assert.Contains(targets, t => t.FullName == "Meziantou.FuzzTesting.Tests.InstanceTargets.Instance");
    }

    [Theory]
    [InlineData("CustomName")]
    [InlineData("InvokerTargets.Span")]
    [InlineData("Meziantou.FuzzTesting.Tests.InvokerTargets.Span")]
    [InlineData("Nullable")]
    public void Find_ByName(string name)
    {
        Assert.NotNull(FuzzTargetDiscovery.Find(Assembly, name));
    }

    [Fact]
    public void Find_Ambiguous()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Find(Assembly, "Target"));
        Assert.Contains("ambiguous", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_NotFound()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Find(Assembly, "DoesNotExist"));
        Assert.Contains("not found", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_NoName_SeveralTargets()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Find(Assembly, null));
        Assert.Contains("several fuzz targets", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_NoTargets()
    {
        var ex = Assert.Throws<FuzzTargetException>(() => FuzzTargetDiscovery.Find(typeof(object).Assembly, null));
        Assert.Contains("No method with [FuzzTarget]", ex.Message, StringComparison.Ordinal);
    }
}

internal static class AmbiguousTargets1
{
    [FuzzTarget]
    public static void Target(int value) => _ = value;
}

internal static class AmbiguousTargets2
{
    [FuzzTarget]
    public static void Target(int value) => _ = value;
}
