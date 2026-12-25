using Meziantou.FuzzTesting;

namespace SelfFuzz;

/// <summary>A list of reads of values that have a fixed size, to run on several inputs: what a target does with <see cref="FuzzInput"/>.</summary>
internal sealed class ReadScript
{
    private const int MaxReads = 8;

    private readonly List<Func<FuzzInput, object>> _reads = [];

    public static ReadScript Read(FuzzInput input)
    {
        var result = new ReadScript();
        var count = (input.ReadByte() % MaxReads) + 1;
        for (var i = 0; i < count; i++)
        {
            result._reads.Add(ReadOne(input));
        }

        return result;
    }

    /// <summary>Returns the values read from the data. The integers are <see cref="long"/>, extended like <c>InputField.Value</c>.</summary>
    public (object[] Values, FuzzInputRead[] Reads) Run(byte[] data)
    {
        var input = new FuzzInput(data, trackReads: true);
        var values = _reads.Select(read => read(input)).ToArray();
        return (values, input.Reads.ToArray());
    }

    private static Func<FuzzInput, object> ReadOne(FuzzInput input)
    {
        switch (input.ReadByte() % 16)
        {
            case 0: return i => (long)i.ReadSByte();
            case 1: return i => (long)i.ReadByte();
            case 2: return i => (long)i.ReadInt16();
            case 3: return i => (long)i.ReadUInt16();
            case 4: return i => (long)i.ReadInt32();
            case 5: return i => (long)i.ReadUInt32();
            case 6: return i => i.ReadInt64();
            case 7: return i => unchecked((long)i.ReadUInt64());
            case 8: return i => (long)i.ReadChar();
            case 9: return i => i.ReadBoolean();
            case 10: return i => i.ReadGuid();
            case 11: return i => i.ReadDecimal();
            case 12: return i => i.ReadDateTimeOffset();
            case 13:
                var length = (int)input.ReadUInt16();
                return i => (long)i.ReadLength(length);

            default:
                var bound1 = input.ReadInt64();
                var bound2 = input.ReadBoolean() ? input.ReadInt64() : unchecked(bound1 + input.ReadUInt16());
                return i => i.ReadInt64InRange(Math.Min(bound1, bound2), Math.Max(bound1, bound2));
        }
    }
}
