using Meziantou.FuzzTesting.Instrumentation;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>The reports that the user doesn't want to see: each line of the files is a pattern for a method, a member or a lock.</summary>
public sealed class RaceSuppressions
{
    private readonly List<string> _patterns = [];

    /// <summary>Adds the patterns of a file: <c>*</c> is a wildcard, and <c>#</c> starts a comment.</summary>
    public void AddFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var line in File.ReadLines(path))
        {
            Add(line);
        }
    }

    internal void Add(string line)
    {
        var comment = line.IndexOf('#', StringComparison.Ordinal);
        var pattern = (comment < 0 ? line : line[..comment]).Trim();
        if (pattern.Length > 0)
        {
            _patterns.Add(pattern);
        }
    }

    /// <summary>Whether a method, a member or a lock of the report matches a pattern.</summary>
    public bool Contains(RaceReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return _patterns.Count > 0
            && (report.Accesses.Any(access => Matches(access.Member, access.Stack))
                || report.DeadlockSides.Any(side => Matches(side.Holds.Name, side.Holds.Stack) || Matches(side.Requests.Name, side.Requests.Stack)));
    }

    private bool Matches(string member, IReadOnlyList<RaceFrame> stack) => Matches(member) || stack.Any(frame => Matches(frame.Method));

    private bool Matches(string name) => _patterns.Exists(pattern => Glob.IsMatch(name, pattern));
}
