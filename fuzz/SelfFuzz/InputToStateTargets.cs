using System.Runtime.InteropServices;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

public static class InputToStateTargets
{
    /// <summary>The candidates are different from each other and from the input, and respect the limits.</summary>
    [FuzzTarget(MaxLength = 512)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    public static void GetCandidates(FuzzInput input)
    {
        CmpLogTable.Reset();
        var count = (input.ReadByte() % 4) + 1;
        for (var site = 0; site < count; site++)
        {
            RecordComparison(input, site);
        }

        var stringKind = input.ReadByte();
        var script = ReadScript.Read(input);
        var maxCandidates = input.ReadByte();
        var extraSize = input.ReadByte();
        var data = input.ReadRemainingBytes();
        var reads = script.Run(data).Reads;
        if ((stringKind & 1) != 0)
        {
            // The same bytes, read as a string
            var source = new FuzzInput(data, trackReads: true);
            var encoding = (stringKind & 2) != 0 ? LosslessUtf8Encoding.Instance : null;
            _ = (stringKind & 4) != 0 ? source.ReadString(encoding: encoding) : source.ReadRemainingString(encoding);
            reads = source.Reads.ToArray();
        }

        var maxSize = data.Length + extraSize;
        var candidates = InputToState.GetCandidates(data, CmpLogTable.Read(), reads, maxSize, maxCandidates);
        if (candidates.Count > maxCandidates)
            throw new InvalidOperationException($"{candidates.Count} candidates, with a maximum of {maxCandidates}");

        var seen = new HashSet<string>(StringComparer.Ordinal) { Convert.ToHexString(data) };
        foreach (var candidate in candidates)
        {
            if (candidate.Length > maxSize)
                throw new InvalidOperationException($"A candidate has {candidate.Length} bytes, with a maximum of {maxSize}");

            if (!seen.Add(Convert.ToHexString(candidate)))
                throw new InvalidOperationException("Not a new input: " + Convert.ToHexString(candidate));
        }
    }

    /// <summary>When an integer read by the target is compared with another value, a candidate makes the target read this value.</summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    public static void ReplaceInteger(FuzzInput input)
    {
        var script = ReadScript.Read(input);
        var index = input.ReadByte();
        var newValue = input.ReadInt64();
        var data = input.ReadRemainingBytes();

        var (_, reads) = script.Run(data);
        var fields = InputFields.GetIntegerFields(data, reads);
        if (fields.Count == 0)
            return;

        var field = fields[index % fields.Count];
        var value = InputFieldsTargets.Fit(field, newValue);

        // A read cut by the end of the input takes the bytes added for the reads after it: InputFields.Apply completes it, not
        // the input-to-state, which only makes local edits
        if (value == field.Value || reads.Take(field.Index).Any(read => read.Length < InputFields.GetSize(read)))
            return;

        CmpLogTable.Reset();
        CmpLog.Compare8(field.Value, value, site: 0, (int)CmpKind.Equal);
        var candidates = InputToState.GetCandidates(data, CmpLogTable.Read(), reads, maxSize: data.Length + 16, maxCandidates: int.MaxValue);
        if (!candidates.Exists(candidate => script.Run(candidate).Values[field.Index].Equals(value)))
            throw new InvalidOperationException($"No candidate replaces {field.Value} by {value} ({field.Read})");
    }

    private static void RecordComparison(FuzzInput input, int site)
    {
        var kind = input.ReadByte();
        switch (kind % 5)
        {
            case 0:
                CmpLog.Compare4(input.ReadInt32(), input.ReadInt32(), site, (int)CmpKind.Equal + (kind / 5 % 10));
                break;

            case 1:
                CmpLog.Compare8(input.ReadInt64(), input.ReadInt64(), site, (int)CmpKind.Equal + (kind / 5 % 10));
                break;

            case 2:
                CmpLog.Switch(input.ReadInt32(), input.ReadByte(), site);
                break;

            case 3:
                // Any char, with unpaired surrogates
                var left = MemoryMarshal.Cast<byte, char>(input.ReadVariableLengthBytes(maxLength: 32));
                var right = MemoryMarshal.Cast<byte, char>(input.ReadVariableLengthBytes(maxLength: 32));
                CmpLog.String(left, right, site, CmpKind.StringEquals, result: false);
                break;

            default:
                CmpLog.Memory(input.ReadVariableLengthBytes(maxLength: 32), input.ReadVariableLengthBytes(maxLength: 32), site, CmpKind.MemoryEquals, result: false);
                break;
        }
    }
}
