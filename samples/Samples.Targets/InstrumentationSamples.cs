using System.Collections;
using System.Text;

namespace Samples.Targets;

/// <summary>
/// Methods using many IL constructs. Tests run them before and after instrumentation and check the results are identical.
/// Each method returns a string describing the path taken.
/// </summary>
public static class InstrumentationSamples
{
    public static string Branches(int value)
    {
        if (value < 0)
            return "negative";

        if (value == 0)
            return "zero";

        if (value > 10 && value % 2 == 0)
            return "big-even";

        return value > 10 ? "big-odd" : "small";
    }

    public static string Loops(int value)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < Math.Abs(value) % 7; i++)
        {
            if (i == 3)
                continue;

            sb.Append(i);
        }

        var j = value;
        while (j > 0)
        {
            j /= 3;
            sb.Append('w');
            if (j == 1)
                break;
        }

        do
        {
            sb.Append('d');
        }
        while (sb.Length < 3);

        return sb.ToString();
    }

    public static string Switch(int value)
    {
        var first = value switch
        {
            0 => "zero",
            1 => "one",
            2 => "two",
            3 => "three",
            4 => "four",
            5 => "five",
            _ => "other",
        };

        string second;
        switch (value.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            case "1": second = "s1"; break;
            case "2": second = "s2"; break;
            case "3": second = "s3"; break;
            case "4": second = "s4"; break;
            case "5": second = "s5"; break;
            case "6": second = "s6"; break;
            case "7": second = "s7"; break;
            case "8": second = "s8"; break;
            default: second = "sx"; break;
        }

        return first + "/" + second;
    }

    public static string Exceptions(int value)
    {
        var sb = new StringBuilder();
        try
        {
            try
            {
                sb.Append("try;");
                if (value < 0)
                    throw new InvalidOperationException("negative");

                if (value == 5)
                    throw new ArgumentException("five");

                if (value == 6)
                    throw new FormatException("six");

                sb.Append("no-throw;");
            }
            catch (InvalidOperationException) when (value == -1)
            {
                sb.Append("filter-minus-one;");
            }
            catch (InvalidOperationException ex)
            {
                sb.Append("catch-ioe:" + ex.Message + ";");
            }
            catch (ArgumentException)
            {
                sb.Append("catch-arg;");
                throw;
            }
            finally
            {
                sb.Append("finally;");
            }
        }
        catch (ArgumentException)
        {
            sb.Append("outer-catch;");
        }
        catch (Exception ex) when (Log(sb, ex))
        {
            sb.Append("never;");
        }
        catch
        {
            sb.Append("catch-all;");
        }
        finally
        {
            sb.Append("outer-finally");
        }

        return sb.ToString();

        static bool Log(StringBuilder sb, Exception ex)
        {
            sb.Append("filter:" + ex.GetType().Name + ";");
            return false;
        }
    }

    public static string LoopWithTryFinally(int value)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 5; i++)
        {
            try
            {
                if (i == value)
                    break;

                if (i % 2 == 0)
                    continue;

                sb.Append(i);
            }
            finally
            {
                sb.Append('f');
            }
        }

        return sb.ToString();
    }

    public static string Async(int value) => AsyncCore(value).GetAwaiter().GetResult();

    private static async Task<string> AsyncCore(int value)
    {
        var result = "start";
        for (var i = 0; i < Math.Abs(value) % 4; i++)
        {
            await Task.Yield();
            result += i;
        }

        try
        {
            if (value == 3)
                throw new InvalidOperationException();

            await Task.Delay(0);
        }
        catch (InvalidOperationException)
        {
            await Task.Yield();
            result += "-caught";
        }

        return result;
    }

    public static string Iterator(int value) => string.Join(",", Sequence(value));

    private static IEnumerable<int> Sequence(int value)
    {
        yield return 0;
        for (var i = 1; i < Math.Abs(value) % 5; i++)
        {
            if (i == 2)
                continue;

            yield return i;
        }

        try
        {
            yield return -1;
        }
        finally
        {
            _ = value;
        }
    }

    public static string Generics(int value)
    {
        var box = new Box<int>(value);
        var stringBox = new Box<string>(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Max(value, 3) + "/" + box.Describe() + "/" + stringBox.Describe() + "/" + Max("a", "b");
    }

    private static T Max<T>(T a, T b)
        where T : IComparable<T>
    {
        return a.CompareTo(b) >= 0 ? a : b;
    }

    public static string Lambdas(int value)
    {
        var offset = value * 2;
        Func<int, int> add = x => x + offset;
        Func<int, bool> isEven = static x => x % 2 == 0;
        var items = Enumerable.Range(0, Math.Abs(value) % 6).Where(isEven).Select(add).ToList();
        return string.Join(",", items) + LocalFunction(value);

        string LocalFunction(int x)
        {
            return x > 3 ? Nested(x) : "small";

            static string Nested(int y) => y % 3 == 0 ? "div3" : "notdiv3";
        }
    }

    public static string Patterns(int value)
    {
        object obj = value switch
        {
            < 0 => "string",
            0 => 0L,
            < 5 => new[] { 1, 2 },
            _ => new Box<int>(value),
        };

        return obj switch
        {
            string s => "s:" + s,
            long l when l == 0 => "zero-long",
            int[] { Length: 2 } array => "array:" + array[1],
            Box<int> { Value: > 10 } box => "big-box:" + box.Value,
            IEnumerable => "enumerable",
            _ => "other",
        };
    }

    public static string Recursion(int value) => Fibonacci(Math.Abs(value) % 15).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static int Fibonacci(int n) => n < 2 ? n : Fibonacci(n - 1) + Fibonacci(n - 2);

    public static string Using(int value)
    {
        var log = new List<string>();
        using (new Disposable(log, "a"))
        {
            if (value > 2)
            {
                using var second = new Disposable(log, "b");
                log.Add("inner");
            }
        }

        return string.Join(",", log);
    }

    public static unsafe string Unsafe(int value)
    {
        Span<int> buffer = stackalloc int[4];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = value + i;

        fixed (int* ptr = buffer)
        {
            return (ptr[0] + ptr[3]).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static Phase s_lastPhase;

    /// <summary>Stores to enum locals, fields (of a class and of a struct) and static fields: the state instrumentation.</summary>
    public static string States(int value)
    {
        var phase = Phase.Idle;
        var machine = new Machine();
        var counter = new PhaseCounter();
        var options = Options.None;
        var result = new StringBuilder();
        for (var i = 0; i < Math.Abs(value) % 6; i++)
        {
            phase = phase switch
            {
                Phase.Idle => Phase.Running,
                Phase.Running => value % 2 == 0 ? Phase.Paused : Phase.Stopped,
                Phase.Paused => Phase.Running,
                _ => Phase.Idle,
            };
            machine.Phase = phase;
            counter.Last = phase;
            s_lastPhase = (Phase)((int)phase ^ 1);
            options |= (Options)(1 << i);
            result.Append((int)phase).Append((int)machine.Phase).Append((int)counter.Last).Append((int)s_lastPhase);
        }

        return result.Append(':').Append((int)options).ToString();
    }

    public static string Comparisons(int value)
    {
        long l = value;
        uint u = (uint)value;
        var result = new StringBuilder();
        if (l > 1_000_000_000_000) result.Append('a');
        if (u > 10) result.Append('b');
        if (value >= 7) result.Append('c');
        if (value <= -7) result.Append('d');
        if (value != 3) result.Append('e');
        var flag = value == 4;
        if (flag) result.Append('f');
        var greater = value > 8;
        result.Append(greater ? 'g' : 'h');
        if ((nint)value < 2) result.Append('i');
        if ("abc".Length == value) result.Append('j');
        if (value.ToString(System.Globalization.CultureInfo.InvariantCulture) == "12") result.Append('k');
        if (value.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith("1", StringComparison.Ordinal)) result.Append('l');
        if (value.ToString(System.Globalization.CultureInfo.InvariantCulture).AsSpan().SequenceEqual("13")) result.Append('m');
        if (BitConverter.GetBytes(value).AsSpan().SequenceEqual(new byte[] { 14, 0, 0, 0 })) result.Append('n');
        if ((double)value > 15.5) result.Append('o');
        return result.ToString();
    }

    public static string Regexes(string value)
    {
        var result = new StringBuilder();
        if (System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-z]+-[0-9]{3}$")) result.Append('a');
        if (System.Text.RegularExpressions.Regex.Match(value, "x+y").Success) result.Append('b');
        if (System.Text.RegularExpressions.Regex.IsMatch(value, "^(GET|POST|DELETE) /items")) result.Append('c');
        return result.ToString();
    }

    // Fast on an input without 'a', exponential on many 'a' followed by another character, and without a match timeout
    private static readonly System.Text.RegularExpressions.Regex BacktrackingRegex = new("^(?:a|aa)+a{40}$", System.Text.RegularExpressions.RegexOptions.None, System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);

    public static bool BacktrackingRegexIsMatch(string value) => BacktrackingRegex.IsMatch(value);

    public static string[] AllMethodNames { get; } =
    [
        nameof(Branches), nameof(Loops), nameof(Switch), nameof(Exceptions), nameof(LoopWithTryFinally), nameof(Async),
        nameof(Iterator), nameof(Generics), nameof(Lambdas), nameof(Patterns), nameof(Recursion), nameof(Using), nameof(Unsafe), nameof(Comparisons), nameof(States),
    ];

    private enum Phase : byte
    {
        Idle,
        Running,
        Paused,
        Stopped,
    }

    [Flags]
    private enum Options
    {
        None = 0,
        A = 1,
        B = 2,
        C = 4,
        D = 8,
        E = 16,
        F = 32,
    }

    private sealed class Machine
    {
        public Phase Phase;
    }

    private struct PhaseCounter
    {
        public Phase Last;
    }

    private sealed class Box<T>(T value)
    {
        public T Value { get; } = value;

        public string Describe() => Value is int i && i > 5 ? "big:" + Value : "box:" + Value;
    }

    private sealed class Disposable(List<string> log, string name) : IDisposable
    {
        public void Dispose() => log.Add("dispose-" + name);
    }
}
