namespace Meziantou.FuzzTesting.IntegrationTests;

/// <summary>A temporary directory containing a copy of Samples.Targets (alone, so only it is instrumented).</summary>
internal sealed class TestDirectory : IDisposable
{
    public TestDirectory()
    {
        Path = Directory.CreateTempSubdirectory("fuzz-cli-").FullName;
        var source = typeof(Samples.Targets.FuzzingTargets).Assembly.Location;
        var targetDirectory = System.IO.Path.Combine(Path, "target");
        Directory.CreateDirectory(targetDirectory);
        SamplesPath = System.IO.Path.Combine(targetDirectory, System.IO.Path.GetFileName(source));
        File.Copy(source, SamplesPath);
        File.Copy(System.IO.Path.ChangeExtension(source, ".pdb"), System.IO.Path.ChangeExtension(SamplesPath, ".pdb"));
    }

    public string Path { get; }

    public string SamplesPath { get; }

    public static string RepositoryRoot
    {
        get
        {
            var directory = AppContext.BaseDirectory;
            while (directory is not null && !File.Exists(System.IO.Path.Combine(directory, "Meziantou.FuzzTesting.slnx")))
            {
                directory = System.IO.Path.GetDirectoryName(directory);
            }

            return directory ?? throw new InvalidOperationException("Repository root not found");
        }
    }

    public string GetPath(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
