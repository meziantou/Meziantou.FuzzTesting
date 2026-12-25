using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;

namespace SelfFuzz;

public static class InputFieldsTargets
{
    /// <summary>
    /// The integers found in the read log are the ones the target read. Once other values are written, the target reads these
    /// values, and the same ones as before for the other reads. The reads of strings and bytes are not covered: one that is cut
    /// by the end of the input reads the values added after it.
    /// </summary>
    [FuzzTarget(MaxLength = 256)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    public static void Apply(FuzzInput input)
    {
        var script = ReadScript.Read(input);
        var changed = input.ReadByte();
        var newValues = Enumerable.Range(0, 8).Select(_ => input.ReadInt64()).ToArray();
        var data = input.ReadRemainingBytes();

        var (values, reads) = script.Run(data);
        var solverReads = InputFields.GetSolverReads(data, reads);
        var expected = (object[])values.Clone();
        var changes = new Dictionary<int, long>();
        foreach (var field in InputFields.GetIntegerFields(data, solverReads))
        {
            if (!values[field.Index].Equals(field.Value))
                throw new InvalidOperationException($"Read {field.Index} ({field.Read}) is {field.Value} instead of {values[field.Index]}");

            if ((changed & (1 << field.Index)) != 0)
            {
                var value = Fit(field, newValues[field.Index]);
                changes.Add(field.Index, value);
                expected[field.Index] = value;
            }
        }

        var result = InputFields.Apply(data, solverReads, changes) ?? throw new InvalidOperationException("The values can't be written");
        var (actual, _) = script.Run(result);
        for (var i = 0; i < expected.Length; i++)
        {
            if (!expected[i].Equals(actual[i]))
                throw new InvalidOperationException($"Read {i} ({reads[i]}) is {actual[i]} instead of {expected[i]}");
        }
    }

    /// <summary>A value the field can have.</summary>
    internal static long Fit(InputField field, long value)
    {
        if (field.IsRange)
        {
            var count = (UInt128)((Int128)field.Read.Maximum - field.Read.Minimum + 1);
            return (long)(field.Read.Minimum + (Int128)(unchecked((ulong)value) % count));
        }

        return (field.Width, field.Signed) switch
        {
            (8, true) => unchecked((sbyte)value),
            (8, false) => unchecked((byte)value),
            (16, true) => unchecked((short)value),
            (16, false) => unchecked((ushort)value),
            (32, true) => unchecked((int)value),
            (32, false) => unchecked((uint)value),
            _ => value,
        };
    }
}
