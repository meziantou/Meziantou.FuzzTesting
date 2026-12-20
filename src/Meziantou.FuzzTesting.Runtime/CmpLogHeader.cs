using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Header of the cmp log region. Layout: header | int hits[SlotCount] | CmpLogEntry entries[SlotCount * HistoryLength].
/// A comparison site uses slot <c>site &amp; (SlotCount - 1)</c> and keeps its last <see cref="HistoryLength"/> comparisons.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct CmpLogHeader
{
    public const int DefaultHistoryLength = 8;
    public const int DefaultSlotCount = 4096;

    /// <summary>Comparisons are recorded only when this is not 0, so the engine can enable the cmp log for some executions only.</summary>
    public int Enabled;
    public int SlotCount;
    public int HistoryLength;
    public int EntrySize;

    /// <summary>Size in bytes of a cmp log region with <paramref name="slotCount"/> slots.</summary>
    public static int GetRegionSize(int slotCount) => sizeof(CmpLogHeader) + (slotCount * sizeof(int)) + (slotCount * DefaultHistoryLength * sizeof(CmpLogEntry));

    /// <summary>Initializes a cmp log region. <paramref name="slotCount"/> must be a power of 2.</summary>
    public static void Initialize(byte* region, int slotCount)
    {
        if (slotCount <= 0 || (slotCount & (slotCount - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(slotCount), "The slot count must be a power of 2");

        new Span<byte>(region, GetRegionSize(slotCount)).Clear();
        var header = (CmpLogHeader*)region;
        header->SlotCount = slotCount;
        header->HistoryLength = DefaultHistoryLength;
        header->EntrySize = sizeof(CmpLogEntry);
    }

    /// <summary>Number of times each slot was hit, indexed by slot.</summary>
    public static Span<int> GetHits(CmpLogHeader* header) => new((int*)(header + 1), header->SlotCount);

    /// <summary>The entries of all slots.</summary>
    public static Span<CmpLogEntry> GetEntries(CmpLogHeader* header) => new((int*)(header + 1) + header->SlotCount, header->SlotCount * header->HistoryLength);

    /// <summary>Clears the hit counters (entries are valid only up to the number of hits, so they don't need to be cleared).</summary>
    public static void Reset(CmpLogHeader* header) => GetHits(header).Clear();

    /// <summary>Returns the recorded entries of all slots.</summary>
    public static List<CmpLogEntry> ReadEntries(CmpLogHeader* header)
    {
        var hits = GetHits(header);
        var entries = GetEntries(header);
        var historyLength = header->HistoryLength;

        // The engine keeps some of these lists (input-to-state), so they are allocated with the exact size: a list that
        // grows by doubling keeps up to half of its capacity unused, and the log can have thousands of entries of 268 bytes
        var total = 0;
        foreach (var hit in hits)
        {
            total += (int)Math.Min((uint)hit, (uint)historyLength);
        }

        var result = new List<CmpLogEntry>(total);
        for (var slot = 0; slot < hits.Length; slot++)
        {
            var count = Math.Min((uint)hits[slot], (uint)historyLength);
            for (var i = 0; i < count; i++)
            {
                result.Add(entries[(slot * historyLength) + i]);
            }
        }

        return result;
    }
}
