using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.FuzzTesting.Engine;

/// <summary>Classifies crashes and computes the hash used to deduplicate them.</summary>
public static class CrashAnalyzer
{
    private const int FrameCountForHash = 5;

    // Windows exit codes (NTSTATUS)
    private const int StatusStackOverflow = unchecked((int)0xC00000FD);
    private const int StatusAccessViolation = unchecked((int)0xC0000005);
    private const int StatusFailFast = unchecked((int)0x80131623);

    // Frames of the fuzzing infrastructure, not interesting to deduplicate crashes
    private static readonly string[] IgnoredFramePrefixes =
    [
        "Meziantou.FuzzTesting.",
        "FuzzTarget_",
        "DynamicClass.FuzzTarget_",
        "System.Runtime.CompilerServices.TaskAwaiter",
        "System.Runtime.ExceptionServices.ExceptionDispatchInfo",
        "System.Threading.Tasks.",
        "System.Threading.ExecutionContext",
        "System.Threading.Thread.",
        "System.RuntimeMethodHandle",
        "System.Reflection.",
    ];

    // Frames from which the rest of a stack trace is the fuzzer calling the target: the generated invoker
    // ("FuzzTarget_<Name>"), the invoker, and the hosts that run it (agent, in-process executor, xUnit regression case)
    private static readonly string[] FuzzerEntryFramePrefixes =
    [
        "FuzzTarget_",
        "DynamicClass.FuzzTarget_",
        "Meziantou.FuzzTesting.Core.FuzzTargetInvoker.",
        "Meziantou.FuzzTesting.Agent.AgentHost.",
        "Meziantou.FuzzTesting.Engine.InProcessExecutor.",
        "Meziantou.FuzzTesting.Xunit.FuzzRegressionCase.",
    ];

    private const string EndOfPreviousLocation = "--- End of stack trace from previous location ---";

    /// <summary>Creates the crash of an exception thrown by the target.</summary>
    public static CrashInfo FromException(CrashKind kind, string? exceptionType, string? message, string? stackTrace, string? output = null)
    {
        var frames = GetExceptionFrames(stackTrace);
        return new CrashInfo
        {
            Kind = kind,
            ExceptionType = exceptionType,
            Message = message,
            StackTrace = RemoveFuzzerFrames(stackTrace),
            Frames = frames,
            Output = output,
            Hash = ComputeHash(kind, exceptionType, frames.Take(FrameCountForHash)),
        };
    }

    /// <summary>Classifies the death of the agent from its exit code and standard error.</summary>
    public static CrashInfo FromProcessExit(int? exitCode, string output)
    {
        output ??= "";
        if (output.Contains("Stack overflow.", StringComparison.Ordinal) || exitCode == StatusStackOverflow)
            return FromStackOverflow(exitCode, output);

        if (output.Contains("OutOfMemoryException", StringComparison.Ordinal))
            return Create(CrashKind.OutOfMemory, "System.OutOfMemoryException", "Out of memory", output, exitCode);

        if (output.Contains("AccessViolationException", StringComparison.Ordinal) || exitCode == StatusAccessViolation || exitCode == 139)
            return Create(CrashKind.AccessViolation, "System.AccessViolationException", FirstLine(output, "AccessViolationException"), output, exitCode);

        if (output.Contains("Process terminated.", StringComparison.Ordinal) || exitCode == StatusFailFast)
            return Create(CrashKind.FailFast, exceptionType: null, FirstLine(output, "Process terminated."), output, exitCode);

        return new CrashInfo
        {
            Kind = CrashKind.UnexpectedExit,
            Message = $"The process exited with code {exitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}",
            ExitCode = exitCode,
            Output = output,
            Hash = ComputeHash(CrashKind.UnexpectedExit, exitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture), []),
        };
    }

    public static CrashInfo Timeout(TimeSpan timeout, string? output) => new()
    {
        Kind = CrashKind.Timeout,
        Message = $"The execution took more than {timeout.TotalMilliseconds:F0} ms",
        Output = output,
        Hash = ComputeHash(CrashKind.Timeout, null, []),
    };

    public static CrashInfo OutOfMemory(string message, string? output) => new()
    {
        Kind = CrashKind.OutOfMemory,
        ExceptionType = "System.OutOfMemoryException",
        Message = message,
        Output = output,
        Hash = ComputeHash(CrashKind.OutOfMemory, null, []),
    };

    /// <summary>Parses the stack printed by the runtime on a stack overflow and folds the recursion.</summary>
    public static CrashInfo FromStackOverflow(int? exitCode, string output)
    {
        var start = output.IndexOf("Stack overflow.", StringComparison.Ordinal);
        var text = start >= 0 ? output[start..] : output;
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

        // .NET 9+ prints "Repeated N times:" followed by the recursive frames between two lines of dashes
        var recursion = new List<string>();
        var others = new List<string>();
        var inRepeat = false;
        var dashCount = 0;
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Repeat", StringComparison.Ordinal) && trimmed.EndsWith("times:", StringComparison.Ordinal))
            {
                inRepeat = true;
                dashCount = 0;
                continue;
            }

            if (trimmed.Length > 0 && trimmed.All(c => c == '-'))
            {
                if (inRepeat && ++dashCount == 2)
                    inRepeat = false;

                continue;
            }

            var frame = NormalizeFrame(trimmed);
            if (frame is null)
                continue;

            (inRepeat ? recursion : others).Add(frame);
        }

        if (recursion.Count == 0)
        {
            // Older runtimes print every frame: the recursion is made of the frames that appear several times
            var counts = others.GroupBy(f => f, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            recursion = others.Where(f => counts[f] > 1).Distinct(StringComparer.Ordinal).ToList();
            others = others.Where(f => counts[f] == 1).ToList();
        }

        var frames = new List<string>();
        frames.AddRange(recursion.Select(f => f + " (recursive)"));
        frames.AddRange(others.Where(f => !IsIgnoredFrame(f)));

        // Use the set of recursive frames (sorted) for the hash: the overflow can happen in any function of the cycle
        var hashFrames = recursion.Count > 0 ? recursion.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal) : frames.Take(FrameCountForHash);
        return new CrashInfo
        {
            Kind = CrashKind.StackOverflow,
            ExceptionType = "System.StackOverflowException",
            Message = recursion.Count > 0 ? "Stack overflow in " + recursion[0] : "Stack overflow",
            StackTrace = string.Join(Environment.NewLine, frames),
            Frames = frames,
            ExitCode = exitCode,
            Output = output,
            Hash = ComputeHash(CrashKind.StackOverflow, null, hashFrames),
        };
    }

    /// <summary>Returns the frames of the innermost exception (the root cause), normalized, without infrastructure frames.</summary>
    public static List<string> GetExceptionFrames(string? stackTrace)
    {
        var frames = new List<string>();
        if (string.IsNullOrEmpty(stackTrace))
            return frames;

        foreach (var line in stackTrace.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("--- End of inner exception stack trace ---", StringComparison.Ordinal))
                break;

            var frame = NormalizeFrame(trimmed);
            if (frame is not null && !IsIgnoredFrame(frame))
            {
                frames.Add(frame);
            }
        }

        return frames;
    }

    /// <summary>
    /// Removes the frames of the fuzzer from a stack trace (as printed by <see cref="Exception.ToString"/> or by the
    /// runtime): from the generated invoker of the target (<c>FuzzTarget_&lt;Name&gt;</c>) or the invoker, down to the
    /// last frame of the block. Other lines (messages, inner exceptions, output of the target) are kept. The frames of
    /// <see cref="CrashInfo.Frames"/> and the hash don't depend on it: they ignore those frames anyway.
    /// </summary>
    [return: NotNullIfNotNull(nameof(stackTrace))]
    public static string? RemoveFuzzerFrames(string? stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace))
            return stackTrace;

        var lines = stackTrace.Split('\n');
        var result = new List<string>(lines.Length);
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!IsFuzzerEntryFrame(lines[i]))
            {
                result.Add(lines[i]);
                continue;
            }

            // An async target: "--- End of stack trace from previous location ---" before the frames of the fuzzer
            var blockStart = result.Count;
            while (blockStart > 0 && IsEndOfPreviousLocation(result[blockStart - 1]))
            {
                blockStart--;
            }

            // Keep the frames when no frame of the target precedes them (e.g. an exception thrown by the invoker itself)
            if (blockStart == 0 || NormalizeFrame(result[blockStart - 1].Trim()) is null)
            {
                result.Add(lines[i]);
                continue;
            }

            result.RemoveRange(blockStart, result.Count - blockStart);
            changed = true;

            // Skip the rest of the frames of the block
            while (i + 1 < lines.Length && (NormalizeFrame(lines[i + 1].Trim()) is not null || IsEndOfPreviousLocation(lines[i + 1])))
            {
                i++;
            }
        }

        if (!changed)
            return stackTrace;

        // With "\r\n" line endings, the last line kept may now end with the "\r" of its line ending
        var trimmed = string.Join('\n', result);
        return stackTrace.EndsWith('\r') ? trimmed : trimmed.TrimEnd('\r');
    }

    private static bool IsEndOfPreviousLocation(string line) => line.Trim().Equals(EndOfPreviousLocation, StringComparison.Ordinal);

    private static bool IsFuzzerEntryFrame(string line)
    {
        var frame = NormalizeFrame(line.Trim());
        return frame is not null && FuzzerEntryFramePrefixes.Any(prefix => frame.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>"at Namespace.Type.Method(Int32 value) in file.cs:line 12" => "Namespace.Type.Method".</summary>
    internal static string? NormalizeFrame(string line)
    {
        if (!line.StartsWith("at ", StringComparison.Ordinal))
            return null;

        var frame = line[3..];
        var parenthesis = frame.IndexOf('(', StringComparison.Ordinal);
        if (parenthesis >= 0)
            frame = frame[..parenthesis];

        // Generic arity and compiler-generated names vary less once normalized
        frame = RemoveGenericArguments(frame);
        return frame.Trim();
    }

    // "Type`1[[System.Int32, ...]].Method" => "Type`1.Method"
    private static string RemoveGenericArguments(string frame)
    {
        var builder = new StringBuilder(frame.Length);
        var depth = 0;
        foreach (var c in frame)
        {
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static bool IsIgnoredFrame(string frame) => IgnoredFramePrefixes.Any(prefix => frame.StartsWith(prefix, StringComparison.Ordinal));

    private static CrashInfo Create(CrashKind kind, string? exceptionType, string? message, string output, int? exitCode)
    {
        // The frames (and the hash) come from the whole output, like before the fuzzer frames were removed from it
        var frames = GetExceptionFrames(output);
        output = RemoveFuzzerFrames(output);
        return new CrashInfo
        {
            Kind = kind,
            ExceptionType = exceptionType,
            Message = message,
            StackTrace = output,
            Frames = frames,
            ExitCode = exitCode,
            Output = output,
            Hash = ComputeHash(kind, exceptionType, frames.Take(FrameCountForHash)),
        };
    }

    private static string? FirstLine(string output, string marker)
    {
        var index = output.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
            return null;

        var end = output.IndexOf('\n', index);
        return (end < 0 ? output[index..] : output[index..end]).Trim();
    }

    private static string ComputeHash(CrashKind kind, string? discriminator, IEnumerable<string> frames)
    {
        var builder = new StringBuilder();
        builder.Append(kind.ToFileName()).Append('\n').Append(discriminator).Append('\n');
        foreach (var frame in frames)
        {
            builder.Append(frame).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))[..16];
    }

}
