using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Connects the hooks called by instrumented code to the shared memory of the fuzzer.
/// When not attached, the hooks write to private buffers and have no visible effect.
/// </summary>
public static unsafe class FuzzRuntime
{
    public const int DefaultCoverageSize = 1 << 16;

    /// <summary>Default size of the extra features (see <see cref="SharedMemoryHeader.ExtraFeatureSize"/>).</summary>
    public const int DefaultExtraFeatureSize = 1 << 14;

    private static readonly byte* DummyCoverage = (byte*)NativeMemory.AllocZeroed(DefaultCoverageSize);
    private static readonly CmpLogHeader* DummyCmpLog = CreateDummyCmpLog();
    private static readonly byte* DummyBlockTrace = (byte*)NativeMemory.AllocZeroed(1);
    private static readonly byte* DummyExtraFeatures = (byte*)NativeMemory.AllocZeroed(DefaultExtraFeatureSize);

    internal static byte* CoverageMap = DummyCoverage;
    internal static int CoverageMask = DefaultCoverageSize - 1;
    internal static CmpLogHeader* CmpLogTable = DummyCmpLog;
    internal static byte* BlockTrace = DummyBlockTrace;
    internal static uint BlockTraceBitMask;
    internal static byte* ExtraFeatures = DummyExtraFeatures;
    internal static int ExtraFeatureMask = DefaultExtraFeatureSize - 1;
    internal static bool ValueProfileEnabled;
    internal static bool ExtraFeaturesWritten;

    private static MemoryMappedFile? s_file;
    private static MemoryMappedViewAccessor? s_view;

    public static bool IsAttached { get; private set; }

    /// <summary>Size of the coverage map in bytes.</summary>
    public static int CoverageSize => CoverageMask + 1;

    /// <summary>The coverage map currently used by the hooks.</summary>
    public static Span<byte> CoverageMapSpan => new(CoverageMap, CoverageSize);

    /// <summary>Size of the extra features in bytes (see <see cref="SharedMemoryHeader.ExtraFeatureSize"/>).</summary>
    public static int ExtraFeatureSize => ExtraFeatureMask + 1;

    /// <summary>The extra features currently used by the hooks.</summary>
    public static Span<byte> ExtraFeatureSpan => new(ExtraFeatures, ExtraFeatureSize);

    /// <summary>
    /// <see langword="true"/> when the comparison hooks record the value profile in the extra features: for each
    /// comparison, how close its operands are (see <see cref="CmpLog"/>).
    /// </summary>
    public static bool ValueProfile
    {
        get => ValueProfileEnabled;
        set => ValueProfileEnabled = value;
    }

    /// <summary>The cmp log table currently used by the hooks.</summary>
    public static CmpLogHeader* CmpLog => CmpLogTable;

    /// <summary>Uses the given memory for the coverage map and the cmp log.</summary>
    /// <param name="coverageMap">Coverage map. Its size must be a power of 2.</param>
    /// <param name="coverageSize">Size of the coverage map.</param>
    /// <param name="cmpLog">Cmp log region initialized with <see cref="CmpLogHeader.Initialize"/>, or <see langword="null"/> to disable the cmp log.</param>
    public static void Attach(byte* coverageMap, int coverageSize, CmpLogHeader* cmpLog) => Attach(coverageMap, coverageSize, cmpLog, extraFeatureSize: 0);

    /// <summary>Uses the given memory for the coverage map, the extra features and the cmp log.</summary>
    /// <param name="coverageMap">Coverage map, followed by the extra features. Its size must be a power of 2.</param>
    /// <param name="coverageSize">Size of the coverage map, without the extra features.</param>
    /// <param name="cmpLog">Cmp log region initialized with <see cref="CmpLogHeader.Initialize"/>, or <see langword="null"/> to disable the cmp log.</param>
    /// <param name="extraFeatureSize">
    /// Size of the extra features, right after the coverage map: 0 for none (the hooks then write them to a private
    /// buffer), or a power of 2.
    /// </param>
    public static void Attach(byte* coverageMap, int coverageSize, CmpLogHeader* cmpLog, int extraFeatureSize)
    {
        if (coverageMap is null)
            throw new ArgumentNullException(nameof(coverageMap));

        if (coverageSize <= 0 || (coverageSize & (coverageSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(coverageSize), "The coverage size must be a power of 2");

        if (extraFeatureSize < 0 || (extraFeatureSize & (extraFeatureSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(extraFeatureSize), "The size of the extra features must be 0 or a power of 2");

        CoverageMask = coverageSize - 1;
        CoverageMap = coverageMap;
        ExtraFeatures = extraFeatureSize > 0 ? coverageMap + coverageSize : DummyExtraFeatures;
        ExtraFeatureMask = (extraFeatureSize > 0 ? extraFeatureSize : DefaultExtraFeatureSize) - 1;
        CmpLogTable = cmpLog is null ? DummyCmpLog : cmpLog;
        IsAttached = true;
    }

    /// <summary>Maps the shared memory file created by the engine and uses its coverage map and cmp log.</summary>
    public static void Attach(string path)
    {
        Detach();
#pragma warning disable CA2000 // Disposed by the mapping
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
#pragma warning restore CA2000
        var (file, view) = Map(stream);
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        pointer += view.PointerOffset;
        s_file = file;
        s_view = view;

        var header = (SharedMemoryHeader*)pointer;
        if (header->Magic != SharedMemoryHeader.ExpectedMagic)
        {
            Detach();
            throw new InvalidOperationException("The file is not a fuzzer shared memory file");
        }

        if (header->Version != SharedMemoryHeader.CurrentVersion)
        {
            var version = header->Version;
            Detach();
            throw new InvalidOperationException($"Unsupported shared memory version {version}, expected {SharedMemoryHeader.CurrentVersion}");
        }

        Attach(pointer + header->CoverageOffset, header->CoverageSize, header->CmpLogSlotCount > 0 ? (CmpLogHeader*)(pointer + header->CmpLogOffset) : null, header->ExtraFeatureSize);
        ValueProfileEnabled = header->ValueProfile != 0;
        if (header->BlockTraceSize > 0)
        {
            AttachBlockTrace(pointer + header->BlockTraceOffset, header->BlockTraceSize);
        }

        if (header->SymbolicSize > 0)
        {
            Symbolic.Attach((SymbolicTraceHeader*)(pointer + header->SymbolicOffset));
        }
    }

    /// <summary>Maps the file. The mapping owns <paramref name="stream"/>, which is disposed if it can't be mapped.</summary>
    private static (MemoryMappedFile File, MemoryMappedViewAccessor View) Map(FileStream stream)
    {
        MemoryMappedFile? file = null;
        try
        {
            file = MemoryMappedFile.CreateFromFile(stream, mapName: null, capacity: 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
            return (file, file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite));
        }
        catch
        {
            file?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Uses the given memory for the block trace bitmap (see <see cref="Coverage.HitTraced"/>).</summary>
    /// <param name="blockTrace">The bitmap.</param>
    /// <param name="size">Size of the bitmap in bytes. It must be a power of 2.</param>
    public static void AttachBlockTrace(byte* blockTrace, int size)
    {
        if (blockTrace is null)
            throw new ArgumentNullException(nameof(blockTrace));

        if (size <= 0 || (size & (size - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(size), "The block trace size must be a power of 2");

        BlockTrace = blockTrace;
        BlockTraceBitMask = (uint)((size * 8L) - 1);
    }

    /// <summary>Stops using the shared memory. The hooks write to private buffers again.</summary>
    public static void Detach()
    {
        CoverageMask = DefaultCoverageSize - 1;
        CoverageMap = DummyCoverage;
        ExtraFeatures = DummyExtraFeatures;
        ExtraFeatureMask = DefaultExtraFeatureSize - 1;
        ValueProfileEnabled = false;
        CmpLogTable = DummyCmpLog;
        IsAttached = false;
        BlockTrace = DummyBlockTrace;
        BlockTraceBitMask = 0;
        Symbolic.Detach();

        if (s_view is not null)
        {
            s_view.SafeMemoryMappedViewHandle.ReleasePointer();
            s_view.Dispose();
            s_view = null;
        }

        s_file?.Dispose();
        s_file = null;
    }

    /// <summary>Clears the coverage map, the extra features and the previous block of the current thread.</summary>
    /// <summary>
    /// Returns <see langword="true"/> if an extra feature was set since the previous call (the region may then be non-zero),
    /// and resets the flag: when it returns <see langword="false"/>, the extra features don't need to be read or cleared.
    /// </summary>
    public static bool TakeExtraFeaturesWritten()
    {
        var result = ExtraFeaturesWritten;
        ExtraFeaturesWritten = false;
        return result;
    }

    public static void ResetCoverage()
    {
        CoverageMapSpan.Clear();
        ExtraFeatureSpan.Clear();
        Coverage.ResetPreviousBlock();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CmpLogHeader* CreateDummyCmpLog()
    {
        // A minimal disabled table: hooks check Enabled before writing.
        var region = (byte*)NativeMemory.AllocZeroed((nuint)CmpLogHeader.GetRegionSize(1));
        CmpLogHeader.Initialize(region, 1);
        return (CmpLogHeader*)region;
    }
}
