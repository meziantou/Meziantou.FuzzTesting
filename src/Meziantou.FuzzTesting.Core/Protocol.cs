using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.FuzzTesting.Core;

/// <summary>Messages exchanged on the pipe between the engine and the agent.</summary>
public enum MessageType : byte
{
    /// <summary>Not a message.</summary>
    None = 0,

    /// <summary>Agent → engine: the target is loaded. Payload: <see cref="FuzzTargetInfo"/> (JSON).</summary>
    Ready = 1,

    // 2 was Run: executions are requested through the ExecutionControl of the shared memory

    /// <summary>Agent → engine: the execution completed with a message (exception...). Payload: <see cref="ExecutionReport"/>. Sent before the response sequence of the <see cref="ExecutionControl"/> changes.</summary>
    Done = 3,

    /// <summary>Agent → engine: the agent cannot start (e.g. target not found). Payload: message.</summary>
    Error = 4,

    /// <summary>Agent → engine: an unhandled exception is terminating the process. Payload: <see cref="ExecutionReport"/>.</summary>
    Crash = 5,

    /// <summary>Engine → agent: exit.</summary>
    Exit = 6,

    /// <summary>Either direction: the sequence of the <see cref="ExecutionControl"/> changed while the other side was blocked on the pipe.</summary>
    Wake = 7,
}

[Flags]
public enum RunFlags
{
    None = 0,

    /// <summary>Record comparisons in the cmp log.</summary>
    CmpLog = 1,

    /// <summary>Record the reads done on the <see cref="FuzzInput"/>.</summary>
    TrackReads = 2,

    /// <summary>Record the symbolic trace (target instrumented for concolic execution).</summary>
    Symbolic = 4,

    /// <summary>
    /// Mutate the input with the custom mutator of the target before running it, and write the result to the input of
    /// the shared memory (see <see cref="ExecutionControl.MutationSeed"/>).
    /// </summary>
    Mutate = 8,

    /// <summary>With <see cref="Mutate"/>: combine the input with the secondary input (cross-over of the custom mutator).</summary>
    CrossOver = 16,

    /// <summary>
    /// Run the inputs of the batch region one after the other (see <see cref="SharedMemory.Batch"/>), and stop at the
    /// first one that fails or may hit new features (see <see cref="CoverageTriage"/>). <see cref="CmpLog"/> applies to the
    /// first input only.
    /// </summary>
    Batch = 32,
}

/// <summary>How an execution ended, as reported by the agent.</summary>
public enum ExecutionOutcome : byte
{
    Success = 0,

    /// <summary>The target threw an exception that is not ignored.</summary>
    Exception = 1,

    /// <summary>The target threw an exception listed in <see cref="FuzzTargetAttribute.IgnoredExceptions"/>.</summary>
    IgnoredException = 2,

    /// <summary>The execution allocated more than the malloc limit.</summary>
    LargeAllocation = 3,

    /// <summary>The target threw an <see cref="OutOfMemoryException"/>.</summary>
    OutOfMemory = 4,

    /// <summary>An exception on another thread is terminating the process.</summary>
    UnhandledException = 5,

    /// <summary>The custom mutator threw an exception or returned an invalid size. The target didn't run.</summary>
    MutatorError = 6,
}

public sealed class ExecutionReport
{
    public ExecutionOutcome Outcome { get; set; }

    public long ElapsedTicks { get; set; }

    public long AllocatedBytes { get; set; }

    public string? ExceptionType { get; set; }

    public string? ExceptionMessage { get; set; }

    public string? StackTrace { get; set; }

    public TimeSpan Elapsed => TimeSpan.FromTicks(ElapsedTicks);

    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Outcome);
        writer.Write(ElapsedTicks);
        writer.Write(AllocatedBytes);
        writer.Write(ExceptionType is not null);
        if (ExceptionType is not null)
        {
            writer.Write(ExceptionType);
            writer.Write(ExceptionMessage ?? "");
            writer.Write(StackTrace ?? "");
        }
    }

    public static ExecutionReport Read(BinaryReader reader)
    {
        var report = new ExecutionReport
        {
            Outcome = (ExecutionOutcome)reader.ReadByte(),
            ElapsedTicks = reader.ReadInt64(),
            AllocatedBytes = reader.ReadInt64(),
        };

        if (reader.ReadBoolean())
        {
            report.ExceptionType = reader.ReadString();
            report.ExceptionMessage = reader.ReadString();
            report.StackTrace = reader.ReadString();
        }

        return report;
    }
}

/// <summary>Information about the fuzz target, sent by the agent once loaded.</summary>
public sealed class FuzzTargetInfo
{
    public string Name { get; set; } = "";

    public string FullName { get; set; } = "";

    public int MaxLength { get; set; }

    public int TimeoutMs { get; set; }

    public int MemoryLimitMB { get; set; }

    public int MallocLimitMB { get; set; }

    public int StackSizeKB { get; set; }

    public string[] IgnoredExceptions { get; set; } = [];

    public int ProcessId { get; set; }

    public string RuntimeVersion { get; set; } = "";

    /// <summary>The parameter types of the method, e.g. <c>(int, string)</c>.</summary>
    public string Parameters { get; set; } = "";

    /// <summary>Why the target can't be fuzzed (unsupported parameter...), when listing targets.</summary>
    public string? Error { get; set; }

    /// <summary>The inputs given with <see cref="FuzzSeedAttribute"/>, <see cref="FuzzSeedSourceAttribute"/> or <see cref="FuzzTargetDefinition.Seeds"/> (not when the targets are listed).</summary>
    public byte[][] Seeds { get; set; } = [];

    /// <summary>The name of each of the <see cref="Seeds"/> (<see cref="FuzzTargetSeed.DisplayName"/>).</summary>
    public string[] SeedNames { get; set; } = [];

    /// <summary>The tokens of <see cref="FuzzDictionaryAttribute"/> or <see cref="FuzzTargetDefinition.Dictionary"/> (not when the targets are listed).</summary>
    public byte[][] Dictionary { get; set; } = [];

    /// <summary>The type of the custom mutator (<see cref="FuzzMutatorAttribute"/>), if any.</summary>
    public string? CustomMutator { get; set; }

    /// <summary>The fraction of the mutations done by the custom mutator.</summary>
    public double CustomMutatorProbability { get; set; }

    /// <summary>The custom mutator implements <see cref="IFuzzMutator.CrossOver"/>.</summary>
    public bool CustomCrossOver { get; set; }

    /// <summary>The agent limits the growth of its address space to the memory limit (macOS, see <c>--address-space-limit-mb</c>).</summary>
    public bool AgentMemoryLimit { get; set; }

    /// <summary>Why the agent could not set the limit of <see cref="AgentMemoryLimit"/>.</summary>
    public string? AgentMemoryLimitError { get; set; }

    /// <param name="target">The target.</param>
    /// <param name="mutator">The custom mutator of the target, if it was created.</param>
    /// <param name="includeInputs">Whether to compute <see cref="Seeds"/> and <see cref="Dictionary"/>: not needed to list the targets.</param>
    public static FuzzTargetInfo Create(FuzzTargetDescriptor target, Core.CustomMutator? mutator = null, bool includeInputs = true)
    {
        var attribute = target.Attribute;
        var mutatorAttribute = mutator?.Attribute ?? Core.CustomMutator.GetAttribute(target);
        return new FuzzTargetInfo
        {
            CustomMutator = mutatorAttribute?.MutatorType.FullName,
            CustomMutatorProbability = mutatorAttribute?.Probability ?? 0,
            CustomCrossOver = mutator?.SupportsCrossOver ?? false,
            Name = target.Name,
            FullName = target.FullName,
            Parameters = "(" + string.Join(", ", target.Method.GetParameters().Select(p => FormatType(p.ParameterType))) + ")",
            MaxLength = attribute.MaxLength,
            TimeoutMs = attribute.TimeoutMs,
            MemoryLimitMB = attribute.MemoryLimitMB,
            MallocLimitMB = attribute.MallocLimitMB,
            StackSizeKB = attribute.StackSizeKB,
            IgnoredExceptions = attribute.IgnoredExceptions?.Select(t => t.FullName ?? t.Name).ToArray() ?? [],
            Seeds = includeInputs ? [.. target.Seeds.Select(s => s.Data)] : [],
            SeedNames = includeInputs ? [.. target.Seeds.Select(s => s.DisplayName)] : [],
            Dictionary = includeInputs ? [.. target.Dictionary] : [],
            ProcessId = Environment.ProcessId,
            RuntimeVersion = Environment.Version.ToString(),
        };
    }

    public static string SerializeList(IEnumerable<FuzzTargetInfo> targets) => JsonSerializer.Serialize(targets.ToArray(), ProtocolJsonContext.Default.FuzzTargetInfoArray);

    public static FuzzTargetInfo[] DeserializeList(string json) => JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.FuzzTargetInfoArray) ?? [];

    private static string FormatType(Type type)
    {
        if (type.IsByRef)
            return FormatType(type.GetElementType()!);

        if (type.IsArray)
            return FormatType(type.GetElementType()!) + "[]";

        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return FormatType(underlying) + "?";

        if (type.IsEnum)
            return type.Name;

        if (type.IsGenericType)
        {
            var name = type.Name;
            var index = name.IndexOf('`', StringComparison.Ordinal);
            return (index < 0 ? name : name[..index]) + "<" + string.Join(", ", type.GetGenericArguments().Select(FormatType)) + ">";
        }

        return Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Byte => "byte",
            TypeCode.SByte => "sbyte",
            TypeCode.Int16 => "short",
            TypeCode.UInt16 => "ushort",
            TypeCode.Int32 => "int",
            TypeCode.UInt32 => "uint",
            TypeCode.Int64 => "long",
            TypeCode.UInt64 => "ulong",
            TypeCode.Char => "char",
            TypeCode.Single => "float",
            TypeCode.Double => "double",
            TypeCode.Decimal => "decimal",
            TypeCode.String => "string",
            _ => type.Name,
        };
    }
}

[JsonSerializable(typeof(FuzzTargetInfo))]
[JsonSerializable(typeof(FuzzTargetInfo[]))]
internal sealed partial class ProtocolJsonContext : JsonSerializerContext
{
}

/// <summary>Reads and writes messages: [int payload length][byte type][payload].</summary>
public sealed class ProtocolStream
{
    private const int HeaderSize = 5;
    private const int MaxPayloadSize = 64 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly byte[] _header = new byte[HeaderSize];
    private readonly ArrayBufferWriter<byte> _writeBuffer = new();
    private readonly Lock _writeLock = new();

    public ProtocolStream(Stream stream)
    {
        _stream = stream;
    }

    public void Write(MessageType type, ReadOnlySpan<byte> payload = default)
    {
        lock (_writeLock)
        {
            _writeBuffer.ResetWrittenCount();
            Span<byte> header = stackalloc byte[HeaderSize];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            header[4] = (byte)type;
            _writeBuffer.Write(header);
            _writeBuffer.Write(payload);
            _stream.Write(_writeBuffer.WrittenSpan);
            _stream.Flush();
        }
    }

    public void WriteReport(MessageType type, ExecutionReport report)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            report.Write(writer);
        }

        Write(type, stream.ToArray());
    }

    public void WriteString(MessageType type, string value) => Write(type, Encoding.UTF8.GetBytes(value));

    public void WriteReady(FuzzTargetInfo info) => Write(MessageType.Ready, JsonSerializer.SerializeToUtf8Bytes(info, ProtocolJsonContext.Default.FuzzTargetInfo));

    /// <summary>Reads the next message. Returns <see langword="null"/> when the other side closed the pipe.</summary>
    public Message? Read()
    {
        if (!ReadExactly(_header))
            return null;

        var length = BinaryPrimitives.ReadInt32LittleEndian(_header);
        if (length is < 0 or > MaxPayloadSize)
            throw new InvalidDataException($"Invalid message length: {length}");

        var payload = length == 0 ? [] : new byte[length];
        if (!ReadExactly(payload))
            return null;

        return new Message((MessageType)_header[4], payload);
    }

    private bool ReadExactly(byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            int read;
            try
            {
                read = _stream.Read(buffer, offset, buffer.Length - offset);
            }
            catch (IOException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            if (read == 0)
                return false;

            offset += read;
        }

        return true;
    }
}

public readonly record struct Message(MessageType Type, byte[] Payload)
{
    public string GetString() => Encoding.UTF8.GetString(Payload);

    public FuzzTargetInfo GetTargetInfo() => JsonSerializer.Deserialize(Payload, ProtocolJsonContext.Default.FuzzTargetInfo) ?? new FuzzTargetInfo();

    public ExecutionReport GetReport()
    {
        using var reader = new BinaryReader(new MemoryStream(Payload), Encoding.UTF8);
        return ExecutionReport.Read(reader);
    }
}
