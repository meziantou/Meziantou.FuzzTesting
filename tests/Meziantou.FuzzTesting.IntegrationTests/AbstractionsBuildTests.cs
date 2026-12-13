using System.Diagnostics;
using System.Text.Json;

namespace Meziantou.FuzzTesting.IntegrationTests;

/// <summary>
/// The props and targets of the Meziantou.FuzzTesting.Abstractions package, imported like NuGet does, in a project that
/// references only this package: the inputs of Corpus/ and Regressions/ are not compiled, embedded or copied.
/// </summary>
public sealed class AbstractionsBuildTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-abstractions-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Build_InputsNamedLikeSources_AreNotCompiled()
    {
        var project = CreateProject(properties: "");
        WriteFile("Corpus/Parser.Parse/seed.cs", "\0\0/* not C#");
        WriteFile("Corpus/Parser.Parse/seed.resx", "not a resx file");
        WriteFile("Regressions/Parser.Parse/exception-0123456789abcdef.cs", "\0 not C# either");

        var (exitCode, output) = await RunDotNetAsync("build", project, "-nologo");
        Assert.True(exitCode == 0, output);

        var items = await GetItemsAsync(project);
        Assert.DoesNotContain(items, item => item.Contains("Corpus", StringComparison.Ordinal) || item.Contains("Regressions", StringComparison.Ordinal));
        Assert.Contains("Compile: Program.cs", items);
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(Path.Combine(_directory, "bin"), "*", SearchOption.AllDirectories), path => path.Contains("Corpus", StringComparison.Ordinal) || path.Contains("Regressions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_DirectoriesSetByTheProject()
    {
        var project = CreateProject(properties: "<FuzzCorpusDirectory>Seeds</FuzzCorpusDirectory><FuzzRegressionsDirectory>Crashes</FuzzRegressionsDirectory>");
        WriteFile("Seeds/Parser.Parse/seed.cs", "\0\0/* not C#");
        WriteFile("Crashes/Parser.Parse/exception-0123456789abcdef.cs", "\0 not C# either");
        WriteFile("Corpus/Helper.cs", "internal static class Helper { }");

        var items = await GetItemsAsync(project);
        Assert.DoesNotContain(items, item => item.Contains("Seeds", StringComparison.Ordinal) || item.Contains("Crashes", StringComparison.Ordinal));

        // Corpus is not an input folder of this project
        Assert.Contains("Compile: Corpus/Helper.cs", items);
    }

    [Theory]
    [InlineData("", "true")]
    [InlineData("<CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>", "false")]
    public async Task ClassLibrary_CopiesThePackagesToTheOutput(string properties, string expected)
    {
        // The agent loads the dependencies of the target from the output folder: a class library must copy its packages
        var project = CreateProject(properties, outputType: "Library");

        // In a file: the output may also contain messages of MSBuild (e.g. when it can't start its server)
        var result = Path.Combine(_directory, "property.txt");
        var (exitCode, output) = await RunDotNetAsync("msbuild", project, "-nologo", "-getProperty:CopyLocalLockFileAssemblies", "-getResultOutputFile:" + result);
        Assert.True(exitCode == 0, output);
        Assert.Equal(expected, (await File.ReadAllTextAsync(result, TestContext.Current.CancellationToken)).Trim());
    }

    [Fact]
    public async Task ClassLibrary_WritesTheRuntimeConfig()
    {
        // The agent runs with the runtime options of the target: a class library must have a runtimeconfig.json
        var project = CreateProject("<PublishAot>true</PublishAot>", outputType: "Library");
        WriteFile("Program.cs", "public static class Targets { }");

        var (exitCode, output) = await RunDotNetAsync("build", project, "-nologo", "-o", Path.Combine(_directory, "out"));
        Assert.True(exitCode == 0, output);

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "out", "Fuzzing.runtimeconfig.json")));
        var properties = document.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");
        Assert.False(properties.GetProperty("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported").GetBoolean());
    }

    [Fact]
    public async Task PublishAot_ClassLibrary_FuzzedWithTheFeatureSwitchesOfNativeAot()
    {
        // The target crashes only when dynamic code is disabled: the agent runs it with the runtime options of native AOT,
        // and calls it without generating code
        var project = CreateProject("<PublishAot>true</PublishAot>", outputType: "Library");
        WriteFile("Program.cs", """
            using System;
            using System.Runtime.CompilerServices;
            using Meziantou.FuzzTesting;

            public static class AotTargets
            {
                [FuzzTarget]
                public static void DynamicCode(int value, ReadOnlySpan<byte> data)
                {
                    if (!RuntimeFeature.IsDynamicCodeSupported)
                        throw new InvalidOperationException("No dynamic code " + (value + data.Length));
                }
            }
            """);

        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await new Cli.CliApplication(output, error).RunAsync(["run", "--project", project, "--output", Path.Combine(_directory, "fuzz"), "--runs", "1000"], TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine(output.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine(error.ToString());
        Assert.Equal(Cli.CliApplication.ExitCrash, exitCode);
        Assert.Contains("==exception== System.InvalidOperationException No dynamic code", output.ToString(), StringComparison.Ordinal);
    }

    private string CreateProject(string properties, string outputType = "Exe")
    {
        var buildTransitive = Path.Combine(TestDirectory.RepositoryRoot, "src", "Meziantou.FuzzTesting.Abstractions", "buildTransitive");
        var project = Path.Combine(_directory, "Fuzzing.csproj");
        File.WriteAllText(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{Path.Combine(buildTransitive, "Meziantou.FuzzTesting.Abstractions.props")}" />
              <PropertyGroup>
                <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
                <OutputType>{outputType}</OutputType>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{typeof(FuzzTargetAttribute).Assembly.Location}" />
              </ItemGroup>
              <Import Project="{Path.Combine(buildTransitive, "Meziantou.FuzzTesting.Abstractions.targets")}" />
            </Project>
            """);
        WriteFile("Program.cs", "System.Console.WriteLine(typeof(Meziantou.FuzzTesting.FuzzTargetAttribute));");
        return project;
    }

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>Returns the items of the project as "Type: path", with '/' as the separator.</summary>
    private async Task<List<string>> GetItemsAsync(string project)
    {
        // In a file: the output may also contain messages of MSBuild (e.g. when it can't start its server)
        var resultFile = Path.Combine(_directory, "items.json");
        var (exitCode, output) = await RunDotNetAsync("msbuild", project, "-nologo", "-getItem:Compile", "-getItem:EmbeddedResource", "-getItem:Content", "-getItem:None", "-getResultOutputFile:" + resultFile);
        Assert.True(exitCode == 0, output);

        var result = new List<string>();
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(resultFile, TestContext.Current.CancellationToken));
        foreach (var itemType in document.RootElement.GetProperty("Items").EnumerateObject())
        {
            foreach (var item in itemType.Value.EnumerateArray())
            {
                result.Add(itemType.Name + ": " + item.GetProperty("Identity").GetString()!.Replace('\\', '/'));
            }
        }

        return result;
    }

    private static async Task<(int ExitCode, string Output)> RunDotNetAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Don't inherit the settings of the SDK running the tests
        startInfo.Environment.Remove("MSBuildExtensionsPath");
        startInfo.Environment.Remove("MSBuildSDKsPath");
        startInfo.Environment.Remove("MSBUILD_EXE_PATH");

        using var process = Process.Start(startInfo)!;
        var cancellationToken = TestContext.Current.CancellationToken;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var output = await stdout + await stderr;
        TestContext.Current.TestOutputHelper?.WriteLine(output);
        return (process.ExitCode, output);
    }
}
