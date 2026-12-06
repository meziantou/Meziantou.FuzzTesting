using Meziantou.FuzzTesting.Cli;
using Meziantou.FuzzTesting.Engine;

namespace Meziantou.FuzzTesting.IntegrationTests;

public sealed class SelfTestTests
{
    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await new CliApplication(output, error).RunAsync(args, TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(output.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine(error.ToString());
        return (exitCode, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task SelfTest_AllCasesPass()
    {
        var (exitCode, output, _) = await RunAsync("selftest");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains($"{SelfTest.Cases.Count}/{SelfTest.Cases.Count} passed", output, StringComparison.Ordinal);
        foreach (var testCase in SelfTest.Cases)
        {
            Assert.Contains(testCase.Name, output, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelfTest_SelectedCases_Verbose()
    {
        var (exitCode, output, _) = await RunAsync("selftest", "--case", "exception", "--case", "Stack-Overflow", "--verbose");
        Assert.Equal(CliApplication.ExitSuccess, exitCode);
        Assert.Contains("2/2 passed", output, StringComparison.Ordinal);
        Assert.Contains("[exception] INFO: Target:", output, StringComparison.Ordinal);
        Assert.DoesNotContain("hang", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelfTest_UnknownCase_Fails()
    {
        var (exitCode, _, error) = await RunAsync("selftest", "--case", "nope");
        Assert.Equal(CliApplication.ExitError, exitCode);
        Assert.Contains("Unknown case 'nope'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatTable_ReportsFailures()
    {
        var results = new[]
        {
            new SelfTestCaseResult { Case = SelfTest.Cases[0], ActualKind = CrashKind.Exception, Caught = true, Classified = true, Deduplicated = true, Saved = true, Reproduced = true, Continued = true },
            new SelfTestCaseResult { Case = SelfTest.Cases[1], Error = "Something failed" },
        };

        var table = SelfTest.FormatTable(results);
        Assert.Contains("PASS", table, StringComparison.Ordinal);
        Assert.Contains("FAIL", table, StringComparison.Ordinal);
        Assert.Contains("stack-overflow: Something failed", table, StringComparison.Ordinal);
        Assert.True(results[0].Passed);
        Assert.False(results[1].Passed);
    }
}
