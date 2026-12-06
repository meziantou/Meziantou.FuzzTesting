using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.FuzzTesting.Core;

/// <summary>Messages exchanged on the pipe between the engine and the agent.</summary>
public enum MessageType : byte
{
    /// <summary>Agent → engine: the target is loaded. Payload: <see cref="FuzzTargetInfo"/> (JSON).</summary>
    Ready = 1,

    /// <summary>Engine → agent: run the input stored in the shared memory. Payload: <see cref="RunFlags"/>.</summary>
    Run = 2,

    /// <summary>Agent → engine: the execution completed. Payload: <see cref="ExecutionReport"/>.</summary>
    Done = 3,

    /// <summary>Agent → engine: the agent cannot start (e.g. target not found). Payload: message.</summary>
    Error = 4,

    /// <summary>Agent → engine: an unhandled exception is terminating the process. Payload: <see cref="ExecutionReport"/>.</summary>
    Crash = 5,

    /// <summary>Engine → agent: exit.</summary>
    Exit = 6,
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

    /// <summary>The inputs given with <see cref="FuzzSeedAttribute"/>.</summary>
    public byte[][] Seeds { get; set; } = [];

    public static FuzzTargetInfo Create(FuzzTargetDescriptor target)
    {
        var attribute = target.Attribute;
        return new FuzzTargetInfo
        {
            Name = target.Name,
            FullName = target.FullName,
            Parameters = "(" + string.Join(", ", target.Method.GetParameters().Select(p => FormatType(p.ParameterType))) + ")",
            MaxLength = attribute.MaxLength,
            TimeoutMs = attribute.TimeoutMs,
            MemoryLimitMB = attribute.MemoryLimitMB,
            MallocLimitMB = attribute.MallocLimitMB,
            StackSizeKB = attribute.StackSizeKB,
            IgnoredExceptions = attribute.IgnoredExceptions?.Select(t => t.FullName ?? t.Name).ToArray() ?? [],
            Seeds = [.. target.Seeds.Select(s => s.Data)],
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
    private readonly MemoryStream _writeBuffer = new();
    private readonly Lock _writeLock = new();

    public ProtocolStream(Stream stream)
    {
        _stream = stream;
    }

    public void Write(MessageType type, ReadOnlySpan<byte> payload = default)
    {
        lock (_writeLock)
        {
            _writeBuffer.SetLength(0);
            Span<byte> header = stackalloc byte[HeaderSize];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            header[4] = (byte)type;
            _writeBuffer.Write(header);
            _writeBuffer.Write(payload);
            _stream.Write(_writeBuffer.GetBuffer(), 0, (int)_writeBuffer.Length);
            _stream.Flush();
        }
    }

    public void WriteRun(RunFlags flags)
    {
        Span<byte> payload = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(payload, (int)flags);
        Write(MessageType.Run, payload);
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
    public RunFlags GetRunFlags() => Payload.Length >= 4 ? (RunFlags)BinaryPrimitives.ReadInt32LittleEndian(Payload) : RunFlags.None;

    public string GetString() => Encoding.UTF8.GetString(Payload);

    public FuzzTargetInfo GetTargetInfo() => JsonSerializer.Deserialize(Payload, ProtocolJsonContext.Default.FuzzTargetInfo) ?? new FuzzTargetInfo();

    public ExecutionReport GetReport()
    {
        using var reader = new BinaryReader(new MemoryStream(Payload), Encoding.UTF8);
        return ExecutionReport.Read(reader);
    }
}
