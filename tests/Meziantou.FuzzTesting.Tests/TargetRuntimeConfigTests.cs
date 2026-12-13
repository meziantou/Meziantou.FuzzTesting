using Meziantou.FuzzTesting.Engine;

namespace Meziantou.FuzzTesting.Tests;

public sealed class TargetRuntimeConfigTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-runtimeconfig-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("""{"runtimeOptions":{"configProperties":{"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported":false}}}""", true)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported":"false"}}}""", true)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported":true}}}""", false)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"System.Globalization.Invariant":true}}}""", false)]
    [InlineData("""{"runtimeOptions":{"tfm":"net10.0"}}""", false)]
    [InlineData("not json", false)]
    public void DisablesDynamicCode(string runtimeConfig, bool expected)
    {
        var assembly = Path.Combine(_directory, "Target.dll");
        File.WriteAllText(Path.Combine(_directory, "Target.runtimeconfig.json"), runtimeConfig);
        Assert.Equal(expected, TargetRuntimeConfig.DisablesDynamicCode(assembly));
    }

    [Fact]
    public void DisablesDynamicCode_NoRuntimeConfig()
    {
        Assert.False(TargetRuntimeConfig.DisablesDynamicCode(Path.Combine(_directory, "Target.dll")));
    }
}
