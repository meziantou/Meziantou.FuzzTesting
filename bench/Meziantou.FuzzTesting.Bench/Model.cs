using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.FuzzTesting.Bench;

internal sealed class BenchException : Exception
{
    public BenchException()
    {
    }

    public BenchException(string message)
        : base(message)
    {
    }

    public BenchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal static class Usage
{
    public const string Text = """
        Fuzzing benchmark of Meziantou.FuzzTesting (see bench/README.md).

        Usage:
          bench run [options]          Runs the targets of bench/benchmark.json with each configuration
          bench report <results.json>  Prints the report of the results of one or more runs

        Options of run:
          --config <name>=<source> [args]  A configuration to compare (repeatable). <source> is 'worktree' (the CLI of
                                           this checkout), 'git:<ref>' (a commit, built once and cached), or the path
                                           of a dotnet-fuzz.dll. [args] are added to 'dotnet fuzz run', except
                                           env:NAME=VALUE, an environment variable of the runs. The first
                                           configuration is the baseline of the report. Default: current=worktree
          --seeds <n>                      Runs per target and configuration, with the seeds 1..n. Default: 5
          --parallel <n>                   Runs at the same time. Default: a third of the cores
          --filter <text>                  Only the targets whose name contains the text (repeatable)
          --scale <factor>                 Multiplies the executions of each target (0.1 for a quick check). Default: 1
          --output <dir>                   Default: bench/results/<date>

        Example:
          bench run --config "main=git:origin/main" --config "branch=worktree"
          bench run --config "default=worktree" --config "concolic=worktree --concolic" --filter Planted
        """;
}

internal sealed class BenchManifest
{
    public List<BenchTarget> Targets { get; set; } = [];
}

internal sealed class BenchTarget
{
    public string Name { get; set; } = "";

    /// <summary><c>coverage</c> or <c>bug</c>.</summary>
    public string Kind { get; set; } = "coverage";

    public long Runs { get; set; }

    public List<string> Include { get; set; } = [];

    [JsonIgnore]
    public bool IsBug => string.Equals(Kind, "bug", StringComparison.OrdinalIgnoreCase);
}

internal sealed class BenchConfig
{
    public string Name { get; set; } = "";

    public string Source { get; set; } = "";

    public List<string> Arguments { get; set; } = [];

    /// <summary>Environment variables of the runs (<c>env:NAME=VALUE</c> in the configuration).</summary>
    public Dictionary<string, string> Environment { get; set; } = [];

    /// <summary>The commit of the CLI, with <c>+dirty</c> when the worktree has changes.</summary>
    public string? Commit { get; set; }

    [JsonIgnore]
    public string CliPath { get; set; } = "";
}

internal sealed class BenchResults
{
    public DateTimeOffset Date { get; set; }

    public string Machine { get; set; } = "";

    public int ProcessorCount { get; set; }

    public int Parallel { get; set; }

    public double? LoadAverageAtStart { get; set; }

    public double? LoadAverageAtEnd { get; set; }

    public List<BenchConfig> Configs { get; set; } = [];

    public List<RunResult> Runs { get; set; } = [];

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };
}

internal sealed class RunResult
{
    public string Config { get; set; } = "";

    public string Target { get; set; } = "";

    public string Kind { get; set; } = "";

    public int Seed { get; set; }

    public long Budget { get; set; }

    public int ExitCode { get; set; }

    public string? Error { get; set; }

    /// <summary>For a <c>bug</c> target: the planted bug was found.</summary>
    public bool Found { get; set; }

    public long Executions { get; set; }

    public int Features { get; set; }

    public int Edges { get; set; }

    public int CorpusCount { get; set; }

    public double ElapsedSeconds { get; set; }

    public double ExecutionsPerSecond { get; set; }

    public long InputToStateExecutions { get; set; }

    public long SolverSuccesses { get; set; }

    public long ConcolicNewInputs { get; set; }
}
