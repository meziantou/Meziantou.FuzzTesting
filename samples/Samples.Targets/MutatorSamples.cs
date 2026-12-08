using System.Buffers.Binary;
using Meziantou.FuzzTesting;

namespace Samples.Targets;

/// <summary>
/// The input is a payload followed by its checksum: only the inputs with a valid checksum reach the parser. Random
/// mutations break the checksum, and the solver can't invert it: a custom mutator that signs the payload is needed.
/// </summary>
public static class MutatorTargets
{
    /// <summary>Without a custom mutator: the bug is behind the checksum.</summary>
    [FuzzTarget(MaxLength = 64)]
    public static void Checksum(ReadOnlySpan<byte> data) => ParseSigned(data);

    /// <summary>The custom mutator keeps the checksum valid.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzMutator(typeof(ChecksumMutator))]
    public static void ChecksumWithMutator(ReadOnlySpan<byte> data) => ParseSigned(data);

    /// <summary>The custom mutator combines inputs only with its cross-over, and only the custom mutator runs.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzMutator(typeof(ChecksumMutator), Probability = 1)]
    public static void ChecksumOnlyMutator(ReadOnlySpan<byte> data) => ParseSigned(data);

    /// <summary>The custom mutator throws.</summary>
    [FuzzTarget]
    [FuzzMutator(typeof(ThrowingMutator), Probability = 1)]
    public static void MutatorThrows(ReadOnlySpan<byte> data)
    {
    }

    /// <summary>The custom mutator returns a size larger than the maximum.</summary>
    [FuzzTarget]
    [FuzzMutator(typeof(InvalidSizeMutator), Probability = 1)]
    public static void MutatorInvalidSize(ReadOnlySpan<byte> data)
    {
    }

    /// <summary>The custom mutator kills the process.</summary>
    [FuzzTarget]
    [FuzzMutator(typeof(FailFastMutator), Probability = 1)]
    public static void MutatorFailFast(ReadOnlySpan<byte> data)
    {
    }

    internal static void ParseSigned(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return;

        var payload = data[..^4];
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[^4..]) != ChecksumMutator.Hash(payload))
            return;

        if (payload.Length >= 3 && payload[0] == 'B')
        {
            if (payload[1] == 'U')
            {
                if (payload[2] == 'G')
                    throw new InvalidOperationException("Found the bug behind the checksum");
            }
        }
    }
}

/// <summary>Mutates the payload of the input, then writes its checksum.</summary>
public sealed class ChecksumMutator : IFuzzMutator
{
    public static uint Hash(ReadOnlySpan<byte> data)
    {
        // FNV-1a
        var hash = 2166136261u;
        foreach (var b in data)
        {
            hash = unchecked((hash ^ b) * 16777619u);
        }

        return hash;
    }

    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        if (maxSize < 4)
            return size;

        // The payload of a signed input, or the whole input
        var payloadSize = size >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data[(size - 4)..size]) == Hash(data[..(size - 4)]) ? size - 4 : Math.Min(size, maxSize - 4);
        switch (random.Next(3))
        {
            case 0 when payloadSize + 4 < maxSize:
                {
                    // Insert a byte
                    var index = random.Next(payloadSize + 1);
                    data[index..payloadSize].CopyTo(data[(index + 1)..]);
                    data[index] = (byte)random.Next(256);
                    payloadSize++;
                    break;
                }

            case 1 when payloadSize > 0:
                // Remove a byte
                var removed = random.Next(payloadSize);
                data[(removed + 1)..payloadSize].CopyTo(data[removed..]);
                payloadSize--;
                break;

            default:
                if (payloadSize > 0)
                {
                    data[random.Next(payloadSize)] = (byte)random.Next(256);
                }

                break;
        }

        return Sign(data, payloadSize);
    }

    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        if (output.Length < 4)
            return -1;

        var first = data1[..Math.Max(0, data1.Length - 4)];
        var second = data2[..Math.Max(0, data2.Length - 4)];
        var split = random.Next(first.Length + 1);
        var payloadSize = Math.Min(split + second.Length, output.Length - 4);
        first[..Math.Min(split, payloadSize)].CopyTo(output);
        if (payloadSize > split)
        {
            second[..(payloadSize - split)].CopyTo(output[split..]);
        }

        return Sign(output, payloadSize);
    }

    private static int Sign(Span<byte> data, int payloadSize)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data[payloadSize..], Hash(data[..payloadSize]));
        return payloadSize + 4;
    }
}

public sealed class ThrowingMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random) => throw new InvalidOperationException("The mutator is broken");
}

public sealed class InvalidSizeMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random) => maxSize + 1;
}

public sealed class FailFastMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        Environment.FailFast("The mutator killed the process");
        return size;
    }
}
