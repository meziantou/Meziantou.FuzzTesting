using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Memory shared by the engine and the agent, backed by a file (named memory-mapped files are not supported on Unix).
/// Layout: <see cref="SharedMemoryHeader"/> | <see cref="ExecutionControl"/> | input | secondary input (int length + bytes) | coverage map and extra features | cmp log | read log (int count + entries) | block trace | symbolic trace | batch | feedback.
/// </summary>
public sealed unsafe class SharedMemory : IDisposable
{
    /// <summary>The prefix of the names of the shared memory files of the agents (see <see cref="DeleteUnusedFiles"/>).</summary>
    public const string AgentFilePrefix = "mzfz-";

    /// <summary>The extension of the shared memory files of the agents.</summary>
    public const string AgentFileExtension = ".shm";

    private const int Alignment = 64;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;
    private bool _disposed;
    private int _batchWriteOffset;

    private SharedMemory(string path, MemoryMappedFile file, MemoryMappedViewAccessor view)
    {
        Path = path;
        _file = file;
        _view = view;
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _pointer = pointer + view.PointerOffset;
    }

    public string Path { get; }

    public SharedMemoryHeader* Header => (SharedMemoryHeader*)_pointer;

    public int InputCapacity => Header->InputCapacity;

    /// <summary>The control block used to hand over executions.</summary>
    public ExecutionControl* Control => (ExecutionControl*)(_pointer + Header->ControlOffset);

    /// <summary>The coverage map: the edges (<see cref="EdgeMapSize"/> bytes), then the extra features (state transitions, value profile).</summary>
    public Span<byte> Coverage => new(_pointer + Header->CoverageOffset, MapSize);

    /// <summary>Size of the edge map: the indexes of the coverage map below it are edges, the others are extra features.</summary>
    public int EdgeMapSize => Header->CoverageSize;

    /// <summary>Size of the coverage map, extra features included.</summary>
    public int MapSize => Header->CoverageSize + Header->ExtraFeatureSize;

    /// <summary>Records the value profile of the comparisons in the extra features (see <see cref="SharedMemoryHeader.ValueProfile"/>). Read by the agent when it attaches.</summary>
    public bool ValueProfile
    {
        get => Header->ValueProfile != 0;
        set => Header->ValueProfile = value ? 1 : 0;
    }

    /// <summary>The cmp log table.</summary>
    public CmpLogHeader* CmpLog => (CmpLogHeader*)(_pointer + Header->CmpLogOffset);

    public int ReadLogCapacity => Header->ReadLogCapacity;

    /// <summary>The block trace bitmap (empty if not enabled): bit <c>id &amp; (size * 8 - 1)</c> is set when block <c>id</c> runs.</summary>
    public Span<byte> BlockTrace => new(_pointer + Header->BlockTraceOffset, Header->BlockTraceSize);

    /// <summary>The symbolic trace of the last execution, or <see langword="null"/> if the shared memory has none.</summary>
    public SymbolicTraceHeader* Symbolic => Header->SymbolicSize > 0 ? (SymbolicTraceHeader*)(_pointer + Header->SymbolicOffset) : null;

    /// <summary>The batch region (see <see cref="RunFlags.Batch"/>), or <see langword="null"/> if the shared memory has none.</summary>
    public byte* Batch => Header->BatchCapacity > 0 ? _pointer + Header->BatchOffset : null;

    public int BatchCapacity => Header->BatchCapacity;

    /// <summary>Number of inputs in the batch region.</summary>
    public int BatchCount => Header->BatchCapacity > 0 ? *(int*)Batch : 0;

    /// <summary>
    /// The buckets seen so far for each edge, published by the engine for the batches (see
    /// <see cref="SharedMemoryHeader.FeedbackOffset"/>). Empty if the shared memory has no batch region.
    /// </summary>
    public Span<byte> Virgin => Header->FeedbackOffset > 0 ? new(_pointer + Header->FeedbackOffset, MapSize) : default;

    /// <summary>For each feature, the length of its smallest corpus input plus 1 (0: none). Empty if the shared memory has no batch region.</summary>
    public Span<int> OwnerLengths => Header->FeedbackOffset > 0 ? new(_pointer + Header->FeedbackOffset + MapSize, MapSize * 8) : default;

    /// <summary>
    /// For each edge, the number of executions that hit it: counted by the agent for the inputs of a batch that found
    /// nothing, and by the engine for the inputs it processes. Empty if the shared memory has no batch region.
    /// </summary>
    public Span<uint> EdgeHits => Header->FeedbackOffset > 0 ? new(_pointer + Header->FeedbackOffset + MapSize + (MapSize * 8 * sizeof(int)), MapSize) : default;

    /// <summary>
    /// For each edge, the largest of the <see cref="OwnerLengths"/> of its features (length + 1, 0: none, at most <see cref="ushort.MaxValue"/>):
    /// an input at least this long can't replace the smallest input of a feature of the edge. 2 bytes per edge, where
    /// <see cref="OwnerLengths"/> has 32: the agent checks it first. Empty if the shared memory has no batch region.
    /// </summary>
    public Span<ushort> MaxOwnerLengths => Header->FeedbackOffset > 0 ? new(_pointer + Header->FeedbackOffset + MapSize + (MapSize * 8 * sizeof(int)) + (MapSize * sizeof(uint)), MapSize) : default;

    /// <summary>
    /// Creates the shared memory file. Used by the engine. With a batch region (<c>batchCapacity</c> greater than 0,
    /// see <see cref="RunFlags.Batch"/>), the shared memory also holds the feedback of the engine.
    /// </summary>
    public static SharedMemory Create(string path, int inputCapacity, int coverageSize = FuzzRuntime.DefaultCoverageSize, int cmpLogSlotCount = CmpLogHeader.DefaultSlotCount, int readLogCapacity = 4096, int blockTraceSize = 0, int symbolicNodeCapacity = 0, int symbolicBranchCapacity = 0, int batchCapacity = 0, int extraFeatureSize = FuzzRuntime.DefaultExtraFeatureSize)
    {
        if (coverageSize <= 0 || (coverageSize & (coverageSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(coverageSize), "The coverage size must be a power of 2");

        if (extraFeatureSize < 0 || (extraFeatureSize & (extraFeatureSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(extraFeatureSize), "The size of the extra features must be 0 or a power of 2");

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputCapacity);
        if (blockTraceSize < 0 || (blockTraceSize & (blockTraceSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(blockTraceSize), "The block trace size must be 0 or a power of 2");

        ArgumentOutOfRangeException.ThrowIfNegative(symbolicNodeCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(symbolicBranchCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(batchCapacity);
        if (batchCapacity > 0 && batchCapacity < sizeof(int) * 2)
            throw new ArgumentOutOfRangeException(nameof(batchCapacity), "The batch region is too small");

        var controlOffset = Align(sizeof(SharedMemoryHeader));
        var inputOffset = Align(controlOffset + sizeof(ExecutionControl));
        var secondaryInputOffset = Align(inputOffset + sizeof(int) + inputCapacity);
        var coverageOffset = Align(secondaryInputOffset + sizeof(int) + inputCapacity);
        var mapSize = coverageSize + extraFeatureSize;
        var cmpLogOffset = Align(coverageOffset + mapSize);
        var readLogOffset = Align(cmpLogOffset + CmpLogHeader.GetRegionSize(cmpLogSlotCount));
        var blockTraceOffset = Align(readLogOffset + sizeof(int) + (readLogCapacity * Unsafe.SizeOf<FuzzInputRead>()));
        var symbolicOffset = Align(blockTraceOffset + blockTraceSize);
        var symbolicSize = symbolicNodeCapacity > 0 ? SymbolicTraceHeader.GetRegionSize(symbolicNodeCapacity, symbolicBranchCapacity) : 0;
        var batchOffset = Align(symbolicOffset + symbolicSize);
        var feedbackOffset = Align(batchOffset + batchCapacity);
        var feedbackSize = batchCapacity > 0 ? mapSize + (mapSize * 8 * sizeof(int)) + (mapSize * sizeof(uint)) + (mapSize * sizeof(ushort)) : 0;
        var totalSize = Align(feedbackOffset + feedbackSize);

        // The space is reserved when the file is created: a file system without room for it (a full /dev/shm: 64 MB in a
        // Docker container by default) fails here with an IOException, instead of killing the process with a SIGBUS when
        // a page of the mapping is first written
#pragma warning disable CA2000 // Disposed by the mapping
        var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.ReadWrite,
            Share = FileShare.ReadWrite | FileShare.Delete,
            PreallocationSize = totalSize,
        });
#pragma warning restore CA2000
        try
        {
            stream.SetLength(totalSize);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        var (file, view) = Map(stream);
        var memory = new SharedMemory(path, file, view);
        new Span<byte>(memory._pointer, totalSize).Clear();

        var header = memory.Header;
        header->Magic = SharedMemoryHeader.ExpectedMagic;
        header->Version = SharedMemoryHeader.CurrentVersion;
        header->TotalSize = totalSize;
        header->ControlOffset = controlOffset;
        header->InputOffset = inputOffset;
        header->InputCapacity = inputCapacity;
        header->SecondaryInputOffset = secondaryInputOffset;
        header->CoverageOffset = coverageOffset;
        header->CoverageSize = coverageSize;
        header->ExtraFeatureSize = extraFeatureSize;
        header->CmpLogOffset = cmpLogOffset;
        header->CmpLogSlotCount = cmpLogSlotCount;
        header->ReadLogOffset = readLogOffset;
        header->ReadLogCapacity = readLogCapacity;
        header->BlockTraceOffset = blockTraceSize > 0 ? blockTraceOffset : 0;
        header->BlockTraceSize = blockTraceSize;
        header->SymbolicOffset = symbolicSize > 0 ? symbolicOffset : 0;
        header->SymbolicSize = symbolicSize;
        header->BatchOffset = batchCapacity > 0 ? batchOffset : 0;
        header->BatchCapacity = batchCapacity;
        header->FeedbackOffset = batchCapacity > 0 ? feedbackOffset : 0;
        if (symbolicSize > 0)
        {
            SymbolicTraceHeader.Initialize(memory._pointer + symbolicOffset, symbolicNodeCapacity, symbolicBranchCapacity);
        }

        CmpLogHeader.Initialize(memory._pointer + cmpLogOffset, cmpLogSlotCount);
        return memory;
    }

    /// <summary>
    /// Deletes the shared memory files of the agents (<c>mzfz-*.shm</c>) of <paramref name="directory"/> that no process
    /// has open: those left by the engines that were killed. Each process that maps a file keeps it open with a shared
    /// lock, so it can't be opened without sharing while an engine or an agent uses it. Does nothing when the locks are
    /// disabled (<c>DOTNET_SYSTEM_IO_DISABLEFILELOCKING</c>). Returns the number of files deleted.
    /// </summary>
    public static int DeleteUnusedFiles(string directory)
    {
        if (IsFileLockingDisabled())
            return 0;

        string[] files;
        try
        {
            files = Directory.GetFiles(directory, AgentFilePrefix + "*" + AgentFileExtension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in files)
        {
            try
            {
                // Fails while a process has the file open (the shared lock of FileStream on Unix, the sharing mode on
                // Windows). A process that has it open is an engine, or an agent of an engine, that is still running: no
                // other process opens it once the engine is gone, so it can be deleted once closed
                new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use, deleted by another engine, or not ours
            }
        }

        return deleted;
    }

    private static bool IsFileLockingDisabled()
    {
        if (AppContext.TryGetSwitch("System.IO.DisableFileLocking", out var disabled) && disabled)
            return true;

        var value = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING");
        return value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opens a shared memory file created by <see cref="Create"/>. Used by the agent.</summary>
    public static SharedMemory Open(string path)
    {
#pragma warning disable CA2000 // Disposed by the mapping
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
#pragma warning restore CA2000
        var (file, view) = Map(stream);
        var memory = new SharedMemory(path, file, view);
        if (memory.Header->Magic != SharedMemoryHeader.ExpectedMagic || memory.Header->Version != SharedMemoryHeader.CurrentVersion)
        {
            memory.Dispose();
            throw new InvalidOperationException("Invalid or incompatible shared memory file");
        }

        return memory;
    }

    /// <summary>The current input.</summary>
    public ReadOnlySpan<byte> Input => new(_pointer + Header->InputOffset + sizeof(int), *(int*)(_pointer + Header->InputOffset));

    public void SetInput(ReadOnlySpan<byte> input)
    {
        if (input.Length > InputCapacity)
            throw new ArgumentException($"The input is longer than the capacity ({InputCapacity} bytes)", nameof(input));

        input.CopyTo(new Span<byte>(_pointer + Header->InputOffset + sizeof(int), InputCapacity));
        *(int*)(_pointer + Header->InputOffset) = input.Length;
    }

    /// <summary>The second input given to the cross-over of a custom mutator.</summary>
    public ReadOnlySpan<byte> SecondaryInput => new(_pointer + Header->SecondaryInputOffset + sizeof(int), *(int*)(_pointer + Header->SecondaryInputOffset));

    public void SetSecondaryInput(ReadOnlySpan<byte> input)
    {
        if (input.Length > InputCapacity)
            throw new ArgumentException($"The input is longer than the capacity ({InputCapacity} bytes)", nameof(input));

        input.CopyTo(new Span<byte>(_pointer + Header->SecondaryInputOffset + sizeof(int), InputCapacity));
        *(int*)(_pointer + Header->SecondaryInputOffset) = input.Length;
    }

    /// <summary>Empties the batch region. Used by the engine before adding the inputs of a batch.</summary>
    public void ClearBatch()
    {
        if (BatchCapacity == 0)
            throw new InvalidOperationException("The shared memory has no batch region");

        *(int*)Batch = 0;
        _batchWriteOffset = sizeof(int);
    }

    /// <summary>Adds an input to the batch region. Returns <see langword="false"/> when it is full.</summary>
    public bool TryAddBatchInput(ReadOnlySpan<byte> input)
    {
        if (BatchCapacity == 0)
            throw new InvalidOperationException("The shared memory has no batch region");

        if (_batchWriteOffset < sizeof(int) || (long)_batchWriteOffset + sizeof(int) + input.Length > BatchCapacity)
            return false;

        var batch = Batch;
        *(int*)(batch + _batchWriteOffset) = input.Length;
        input.CopyTo(new Span<byte>(batch + _batchWriteOffset + sizeof(int), input.Length));
        _batchWriteOffset += sizeof(int) + input.Length;
        (*(int*)batch)++;
        return true;
    }

    /// <summary>Returns an input of the batch region.</summary>
    public ReadOnlySpan<byte> GetBatchInput(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, BatchCount);
        var position = Batch + sizeof(int);
        for (var i = 0; i < index; i++)
        {
            position += sizeof(int) + *(int*)position;
        }

        return new ReadOnlySpan<byte>(position + sizeof(int), *(int*)position);
    }

    /// <summary>
    /// Publishes the features of a corpus input for the batches: marks them as seen, and records
    /// <paramref name="length"/> when it is smaller than the smallest input known for the feature. Does nothing if the
    /// shared memory has no batch region.
    /// </summary>
    public void PublishFeatures(ReadOnlySpan<int> features, int length)
    {
        if (Header->FeedbackOffset == 0)
            return;

        var virgin = Virgin;
        var owners = OwnerLengths;
        var maxOwners = MaxOwnerLengths;
        foreach (var feature in features)
        {
            var edge = feature >> 3;
            virgin[edge] |= (byte)(1 << (feature & 7));
            var current = owners[feature];
            if (current == 0 || current - 1 > length)
            {
                owners[feature] = length + 1;

                // The largest owner of the edge may have changed (decreased, or a first owner)
                var max = 0;
                foreach (var owner in owners.Slice(edge << 3, 8))
                {
                    max = Math.Max(max, owner);
                }

                maxOwners[edge] = (ushort)Math.Min(max, ushort.MaxValue);
            }
        }
    }

    /// <summary>The reads done by the target during the last execution, when read tracking was enabled.</summary>
    public ReadOnlySpan<FuzzInputRead> ReadLog
    {
        get
        {
            var count = Math.Min(*(int*)(_pointer + Header->ReadLogOffset), ReadLogCapacity);
            return new ReadOnlySpan<FuzzInputRead>(_pointer + Header->ReadLogOffset + sizeof(int), Math.Max(count, 0));
        }
    }

    /// <summary>Stores the reads of an execution. Reads beyond the capacity are dropped.</summary>
    public void SetReadLog(ReadOnlySpan<FuzzInputRead> reads)
    {
        var count = Math.Min(reads.Length, ReadLogCapacity);
        reads[..count].CopyTo(new Span<FuzzInputRead>(_pointer + Header->ReadLogOffset + sizeof(int), ReadLogCapacity));
        *(int*)(_pointer + Header->ReadLogOffset) = count;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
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

    private static int Align(int value) => (value + Alignment - 1) & ~(Alignment - 1);
}
