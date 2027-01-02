using System.Globalization;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>Runs processes with the race detector, and reads what it finds in all of them.</summary>
internal sealed class RaceDetectorSession : IDisposable
{
    /// <summary>The timeouts are multiplied by this number, as the detector makes the program slower.</summary>
    public const int TimeoutFactor = 10;

    private const string VariablePrefix = "MEZIANTOU_RACE_";

    private readonly RaceDetectorOptions _options;
    private readonly string _directory = Directory.CreateTempSubdirectory("mzfz-race-").FullName;
    private readonly SortedDictionary<string, RaceDetectorLog> _logs = new(StringComparer.Ordinal);
    private readonly RaceSymbols _symbols = new();

    public RaceDetectorSession(RaceDetectorOptions options)
    {
        if (options.MemoryLimitMB <= 0)
            throw new ArgumentException("The memory limit of the detector must be positive", nameof(options));

        _options = options;
    }

    /// <summary>What the detector can use in a process: its history, and the code that it adds to the methods.</summary>
    public int ReservedMemoryMB => _options.MemoryLimitMB + 512;

    /// <summary>The processes that loaded the detector, from the first one.</summary>
    public IReadOnlyCollection<RaceDetectorLog> Processes => _logs.Values;

    public void Dispose()
    {
        _symbols.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A process that is still running uses its log
        }
    }

    /// <summary>Adds the variables that run a process, and the ones that it starts, with the detector.</summary>
    public void AddVariables(IDictionary<string, string?> environment)
    {
        foreach (var name in environment.Keys.Where(name => name.StartsWith(VariablePrefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            environment.Remove(name);
        }

        RaceDetectorLibrary.AddVariables(environment, _options.LibraryPath, _directory);
        environment[VariablePrefix + "LOG"] = _directory;
        environment[VariablePrefix + "MEMORY"] = _options.MemoryLimitMB.ToString(CultureInfo.InvariantCulture);
        if (_options.Include.Count > 0)
        {
            environment[VariablePrefix + "INCLUDE"] = string.Join(';', _options.Include);
        }

        if (_options.Exclude.Count > 0)
        {
            environment[VariablePrefix + "EXCLUDE"] = string.Join(';', _options.Exclude);
        }

        if (!_options.Deadlocks)
        {
            environment[VariablePrefix + "DEADLOCKS"] = "0";
        }

        if (_options.Delay)
        {
            environment[VariablePrefix + "DELAY"] = "1";
            if (_options.Seed is { } seed)
            {
                environment[VariablePrefix + "SEED"] = seed.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Reads what the processes wrote since the last call.</summary>
    public List<RaceOccurrence> Read()
    {
        foreach (var path in Directory.EnumerateFiles(_directory, "*.jsonl"))
        {
            if (!_logs.ContainsKey(path))
            {
                _logs.Add(path, new RaceDetectorLog(path, _symbols));
            }
        }

        return [.. _logs.Values.SelectMany(log => log.Read())];
    }

    /// <summary>The detector must never find nothing because it didn't work.</summary>
    /// <exception cref="FuzzerException">The detector doesn't work in a process, or no code was checked.</exception>
    public void ThrowIfNotActive()
    {
        if (_logs.Values.SelectMany(log => log.Errors).FirstOrDefault() is { } error)
            throw new FuzzerException("The race detector failed: " + error);

        if (!_logs.Values.Any(log => log.IsReady))
            throw new FuzzerException("The race detector was not loaded by any process: nothing was checked. It needs a .NET 10 or 11 process, x64 or Arm64, that is not compiled with native AOT.");
    }

    /// <exception cref="FuzzerException">No assembly was checked.</exception>
    public void ThrowIfNothingChecked()
    {
        if (!_logs.Values.Any(log => log.CheckedModules.Count > 0))
            throw new FuzzerException("The race detector checked no assembly: nothing was checked. Use --include to choose the assemblies.");
    }
}
