using System.Globalization;
using System.Text.Json;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>Targets guarded by lookups done in the framework: needs the collection, JSON and parse hooks.</summary>
public static class LookupTargets
{
    private static readonly Dictionary<string, int> Commands = new(StringComparer.Ordinal)
    {
        ["help"] = 0, ["list"] = 1, ["show"] = 2, ["create"] = 3, ["delete"] = 4, ["rename"] = 5, ["copy"] = 6,
        ["move"] = 7, ["export"] = 8, ["import"] = 9, ["login"] = 10, ["logout"] = 11, ["status"] = 12, ["shutdown"] = 13,
    };

    private static readonly Dictionary<string, Token> Tokens = new(StringComparer.Ordinal)
    {
        ["open"] = Token.Open, ["read"] = Token.Read, ["write"] = Token.Write, ["seek"] = Token.Seek, ["flush"] = Token.Flush,
        ["close"] = Token.Close, ["lock"] = Token.Lock, ["unlock"] = Token.Unlock,
    };

    private static readonly Dictionary<(SessionState State, Token Token), SessionState> Transitions = new()
    {
        [(SessionState.Closed, Token.Open)] = SessionState.Opened,
        [(SessionState.Opened, Token.Lock)] = SessionState.Locked,
        [(SessionState.Locked, Token.Write)] = SessionState.Written,
        [(SessionState.Written, Token.Flush)] = SessionState.Flushed,
        [(SessionState.Flushed, Token.Unlock)] = SessionState.Unlocked,
        [(SessionState.Unlocked, Token.Close)] = SessionState.Done,
    };

    /// <summary>
    /// A state machine driven by a table: every step runs the same code, so the coverage doesn't change as the session
    /// goes further. The state is an enum: its transitions are the feedback (state instrumentation).
    /// </summary>
    [FuzzTarget(MaxLength = 128)]
    public static void Session(FuzzInput input)
    {
        var state = SessionState.Closed;
        foreach (var word in input.ReadRemainingString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Tokens.TryGetValue(word, out var token))
                return;

            state = Transitions.TryGetValue((state, token), out var next) ? next : SessionState.Closed;
            if (state == SessionState.Done)
                throw new InvalidOperationException("Found the session");
        }
    }

    /// <summary>A keyword table: the command must be one of the keys.</summary>
    [FuzzTarget]
    public static void Command(FuzzInput input)
    {
        var command = input.ReadRemainingString();
        if (Commands.TryGetValue(command, out var id) && id == 13)
            throw new InvalidOperationException("Found the shutdown command");
    }

    /// <summary>A JSON property name compared by the reader.</summary>
    [FuzzTarget]
    public static void JsonProperty(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Utf8JsonReader(data);
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("timeout"))
                    throw new InvalidOperationException("Found the timeout property");
            }
        }
        catch (JsonException)
        {
        }
    }

    /// <summary>A date with an exact format, then a check of its year.</summary>
    [FuzzTarget]
    public static void Date(FuzzInput input)
    {
        var text = input.ReadRemainingString();
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year == 2031)
            throw new InvalidOperationException("Found the date");
    }
}

internal enum Token
{
    Open,
    Read,
    Write,
    Seek,
    Flush,
    Close,
    Lock,
    Unlock,
}

internal enum SessionState
{
    Closed,
    Opened,
    Locked,
    Written,
    Flushed,
    Unlocked,
    Done,
}
