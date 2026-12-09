using System.Buffers.Binary;

namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>
/// The coverage edge of each outcome of the branches instrumented for concolic execution, so the engine can skip the
/// outcomes the fuzzer already covered. Written next to each assembly instrumented for concolic execution.
/// </summary>
/// <remarks>
/// The edge of an outcome goes from the block that contains the branch to the first block of the outcome, with the ids of
/// the coverage instrumentation (<c>Coverage.Hit</c>). It is not the edge the execution records when a call to
/// instrumented code is between the start of the block and the branch: the outcome then looks not covered.
/// </remarks>
public static class BranchOutcomeMap
{
    public const string FileExtension = ".fuzzbranches";

    /// <summary>Writes the branches of <paramref name="points"/> that have <see cref="InstrumentationPoint.Blocks"/>.</summary>
    public static void Save(string path, IEnumerable<InstrumentationPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        using var stream = File.Create(path);
        Span<byte> buffer = stackalloc byte[4];
        foreach (var point in points)
        {
            if (point.Blocks is not { Length: >= 2 } blocks)
                continue;

            Write(stream, buffer, point.Id);
            Write(stream, buffer, point.Kind == "Switch" ? -blocks.Length : blocks.Length);
            foreach (var block in blocks)
            {
                Write(stream, buffer, block);
            }
        }

        static void Write(Stream stream, Span<byte> buffer, int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            stream.Write(buffer);
        }
    }

    /// <summary>Adds the branches of a file to <paramref name="branches"/>.</summary>
    public static void Load(string path, Dictionary<int, BranchBlocks> branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        var data = File.ReadAllBytes(path).AsSpan();
        while (data.Length >= 8)
        {
            var site = BinaryPrimitives.ReadInt32LittleEndian(data);
            var count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            var isSwitch = count < 0;
            count = Math.Abs(count);
            data = data[8..];
            if (count < 2 || data.Length < count * 4)
                break;

            var blocks = new int[count];
            for (var i = 0; i < count; i++)
            {
                blocks[i] = BinaryPrimitives.ReadInt32LittleEndian(data[(i * 4)..]);
            }

            data = data[(count * 4)..];
            branches.TryAdd(site, new BranchBlocks(isSwitch, blocks));
        }
    }
}

/// <summary>The coverage blocks of a branch: the block that contains it, then the block of each outcome.</summary>
/// <param name="IsSwitch">The branch is a switch: the outcomes are the default (-1) then the cases (0 to n - 1); otherwise 0 then 1.</param>
/// <param name="Blocks">The block of the branch, then the block of each outcome.</param>
public readonly record struct BranchBlocks(bool IsSwitch, int[] Blocks)
{
    /// <summary>Returns the index of the coverage edge of <paramref name="outcome"/>, or -1 if it is unknown.</summary>
    public int GetEdge(int outcome, int edgeMask)
    {
        var index = IsSwitch ? outcome + 2 : outcome + 1;
        if (index < 1 || index >= Blocks.Length)
            return -1;

        // Coverage.Hit: the edge of block b after block a is b ^ (a >> 1)
        return (Blocks[index] ^ (Blocks[0] >> 1)) & edgeMask;
    }
}
