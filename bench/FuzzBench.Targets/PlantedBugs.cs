using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Meziantou.FuzzTesting;

namespace FuzzBench.Targets;

/// <summary>
/// Targets with a planted bug. The benchmark measures the number of executions needed to find it (or that it is not
/// found within the budget). Each target needs a different technique of the fuzzer.
/// </summary>
public static class PlantedBugs
{
    private static readonly FrozenDictionary<string, Keyword> Keywords = new Dictionary<string, Keyword>(StringComparer.Ordinal)
    {
        ["select"] = Keyword.Select, ["insert"] = Keyword.Insert, ["update"] = Keyword.Update, ["delete"] = Keyword.Delete,
        ["begin"] = Keyword.Begin, ["commit"] = Keyword.Commit, ["rollback"] = Keyword.Rollback, ["transaction"] = Keyword.Transaction,
        ["isolation"] = Keyword.Isolation, ["level"] = Keyword.Level, ["serializable"] = Keyword.Serializable, ["snapshot"] = Keyword.Snapshot,
        ["where"] = Keyword.Where, ["from"] = Keyword.From, ["into"] = Keyword.Into, ["values"] = Keyword.Values,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private enum Keyword
    {
        Select, Insert, Update, Delete, Begin, Commit, Rollback, Transaction, Isolation, Level, Serializable, Snapshot, Where, From, Into, Values,
    }

    /// <summary>A version number checked field by field after <c>int.TryParse</c> (parse hooks, input-to-state).</summary>
    [FuzzTarget(MaxLength = 64)]
    public static void Version(FuzzInput input)
    {
        var text = input.ReadRemainingString();
        var parts = text.Split('.', 3);
        if (parts.Length != 3)
            return;

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) || major != 4242)
            return;

        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor) || minor != 17)
            return;

        var dash = parts[2].IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !int.TryParse(parts[2].AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var patch) || patch != 7)
            return;

        if (parts[2].AsSpan(dash + 1).SequenceEqual("rc"))
            throw new InvalidOperationException("Planted bug: Version");
    }

    /// <summary>
    /// A statement made of keywords found in a frozen dictionary (the lookups are hooked: a missing key is compared with
    /// keys of the dictionary). The progress through the sequence is not visible in the coverage: the same blocks count
    /// the matches, so "begin into begin" has the features of "begin transaction".
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    public static void KeywordSequence(FuzzInput input)
    {
        Keyword[] expected = [Keyword.Begin, Keyword.Transaction, Keyword.Isolation, Keyword.Level, Keyword.Serializable];
        var state = 0;
        foreach (var token in input.ReadRemainingString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Keywords.TryGetValue(token, out var keyword))
                return;

            if (keyword != expected[state])
            {
                state = 0;
                continue;
            }

            state++;
            if (state == expected.Length)
                throw new InvalidOperationException("Planted bug: KeywordSequence");
        }
    }

    private static readonly FrozenDictionary<(TransactionState State, Keyword Keyword), TransactionState> TransactionTransitions = new Dictionary<(TransactionState, Keyword), TransactionState>
    {
        [(TransactionState.None, Keyword.Begin)] = TransactionState.Begun,
        [(TransactionState.Begun, Keyword.Transaction)] = TransactionState.InTransaction,
        [(TransactionState.InTransaction, Keyword.Isolation)] = TransactionState.Isolation,
        [(TransactionState.Isolation, Keyword.Level)] = TransactionState.Level,
        [(TransactionState.Level, Keyword.Serializable)] = TransactionState.Serializable,
        [(TransactionState.Serializable, Keyword.Commit)] = TransactionState.Committed,
    }.ToFrozenDictionary();

    private enum TransactionState
    {
        None, Begun, InTransaction, Isolation, Level, Serializable, Committed,
    }

    /// <summary>
    /// The statement of <see cref="KeywordSequence"/> parsed by a state machine driven by a table, with the state in an
    /// enum: every step runs the same code, so only the transitions of the state show the progress.
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    public static void TransactionStateMachine(FuzzInput input)
    {
        var state = TransactionState.None;
        foreach (var token in input.ReadRemainingString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Keywords.TryGetValue(token, out var keyword))
                return;

            state = TransactionTransitions.TryGetValue((state, keyword), out var next) ? next : TransactionState.None;
            if (state == TransactionState.Committed)
                throw new InvalidOperationException("Planted bug: TransactionStateMachine");
        }
    }

    /// <summary>An INI file with several conditions in different sections: depth, each step is reached by few inputs.</summary>
    [FuzzTarget(MaxLength = 512)]
    public static void Ini(FuzzInput input)
    {
        string? section = null;
        var serverPort = 0;
        var tlsMode = "";
        var tlsVersion = 0;
        foreach (var rawLine in input.ReadRemainingString().Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';')
                continue;

            if (line[0] == '[')
            {
                if (line[^1] != ']')
                    return;

                section = line[1..^1];
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
                return;

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (section == "server" && key == "port" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            {
                serverPort = port;
            }
            else if (section == "tls")
            {
                if (key == "mode")
                    tlsMode = value;
                else if (key == "version" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                    tlsVersion = version;
            }
        }

        if (serverPort == 8443 && tlsMode == "strict" && tlsVersion > 12)
            throw new InvalidOperationException("Planted bug: Ini");
    }

    /// <summary>
    /// A nested JSON property read with <see cref="Utf8JsonReader"/> (JSON hooks). The reader is not instrumented, so the
    /// seed gives the structure, like a sample file would.
    /// </summary>
    [FuzzTarget(MaxLength = 512)]
    [FuzzSeed("""{"name":{"key":"value","count":1}}""")]
    public static void JsonProperty(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Utf8JsonReader(data);
            var inUser = false;
            var role = false;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
                {
                    inUser = reader.ValueTextEquals("user");
                }
                else if (inUser && reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 2)
                {
                    var isRole = reader.ValueTextEquals("role");
                    var isLevel = reader.ValueTextEquals("level");
                    if (!reader.Read())
                        return;

                    if (isRole && reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("admin"))
                    {
                        role = true;
                    }
                    else if (role && isLevel && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var level) && level == 3)
                    {
                        throw new InvalidOperationException("Planted bug: JsonProperty");
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
        catch (FormatException)
        {
        }
    }

    /// <summary>A packet with a checksum over the payload: the checksum is computed, not read from the input.</summary>
    [FuzzTarget(MaxLength = 64)]
    public static void Checksum(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 'P' || data[1] != 'K')
            return;

        var length = data[2];
        if (data.Length < 4 + length)
            return;

        var payload = data.Slice(3, length);
        byte sum = 0;
        foreach (var b in payload)
            sum = unchecked((byte)(sum + b));

        if (data[3 + length] != sum)
            return;

        if (payload.StartsWith("BOOM"u8))
            throw new InvalidOperationException("Planted bug: Checksum");
    }

    /// <summary>Characters checked through arithmetic: input-to-state doesn't apply, the solver does.</summary>
    [FuzzTarget(MaxLength = 64)]
    public static void AffineBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && (data[0] * 7) + 13 == 503)
        {
            if ((data[1] * 5) - 9 == 416)
            {
                if (data[2] - 'A' == 25)
                {
                    if ((data[3] * 3) + 1 == 271)
                        throw new InvalidOperationException("Planted bug: AffineBytes");
                }
            }
        }
    }

    /// <summary>Each condition depends on both values: only concolic execution models them.</summary>
    [FuzzTarget]
    public static void CoupledEquations(int a, int b)
    {
        if (unchecked(a + b) == 0x2222221)
        {
            if (unchecked(a - b) == 0x2468AD)
                throw new InvalidOperationException("Planted bug: CoupledEquations");
        }
    }

    /// <summary>Each condition combines characters of the key and of the value of <c>key=value</c>: only concolic execution with symbolic characters models them.</summary>
    [FuzzTarget]
    public static void KeyValueEquations(FuzzInput input)
    {
        var parts = input.ReadRemainingString().Split('=');
        if (parts.Length != 2 || parts[0].Length != 4 || parts[1].Length != 4)
            return;

        var key = parts[0];
        var value = parts[1];
        for (var i = 0; i < 4; i++)
        {
            if (key[i] + value[i] != "port"[i] + "8443"[i] || key[i] - value[i] != "port"[i] - "8443"[i])
                return;
        }

        throw new InvalidOperationException("Planted bug: KeyValueEquations");
    }

    /// <summary>Two equations on numbers parsed from the input (<c>a,b</c>): the operands are computed from the digits, input-to-state doesn't apply.</summary>
    [FuzzTarget(MaxLength = 64)]
    public static void ParsedEquations(FuzzInput input)
    {
        var parts = input.ReadRemainingString().Split(',');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var a)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var b))
        {
            return;
        }

        if (a + b == 5555 && a - b == 3087)
            throw new InvalidOperationException("Planted bug: ParsedEquations");
    }
}
