using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// Memory shared by the engine and the agent, backed by a file (named memory-mapped files are not supported on Unix).
/// Layout: <see cref="SharedMemoryHeader"/> | input (int length + bytes) | coverage map | cmp log | read log (int count + entries) | block trace | symbolic trace.
/// </summary>
public sealed unsafe class SharedMemory : IDisposable
{
    private const int Alignment = 64;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;
    private bool _disposed;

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

    /// <summary>The coverage map.</summary>
    public Span<byte> Coverage => new(_pointer + Header->CoverageOffset, Header->CoverageSize);

    /// <summary>The cmp log table.</summary>
    public CmpLogHeader* CmpLog => (CmpLogHeader*)(_pointer + Header->CmpLogOffset);

    public int ReadLogCapacity => Header->ReadLogCapacity;

    /// <summary>The block trace bitmap (empty if not enabled): bit <c>id &amp; (size * 8 - 1)</c> is set when block <c>id</c> runs.</summary>
    public Span<byte> BlockTrace => new(_pointer + Header->BlockTraceOffset, Header->BlockTraceSize);

    /// <summary>The symbolic trace of the last execution, or <see langword="null"/> if the shared memory has none.</summary>
    public SymbolicTraceHeader* Symbolic => Header->SymbolicSize > 0 ? (SymbolicTraceHeader*)(_pointer + Header->SymbolicOffset) : null;

    /// <summary>Creates the shared memory file. Used by the engine.</summary>
    public static SharedMemory Create(string path, int inputCapacity, int coverageSize = FuzzRuntime.DefaultCoverageSize, int cmpLogSlotCount = CmpLogHeader.DefaultSlotCount, int readLogCapacity = 4096, int blockTraceSize = 0, int symbolicNodeCapacity = 0, int symbolicBranchCapacity = 0)
    {
        if (coverageSize <= 0 || (coverageSize & (coverageSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(coverageSize), "The coverage size must be a power of 2");

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputCapacity);
        if (blockTraceSize < 0 || (blockTraceSize & (blockTraceSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(blockTraceSize), "The block trace size must be 0 or a power of 2");

        ArgumentOutOfRangeException.ThrowIfNegative(symbolicNodeCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(symbolicBranchCapacity);

        var inputOffset = Align(sizeof(SharedMemoryHeader));
        var coverageOffset = Align(inputOffset + sizeof(int) + inputCapacity);
        var cmpLogOffset = Align(coverageOffset + coverageSize);
        var readLogOffset = Align(cmpLogOffset + CmpLogHeader.GetRegionSize(cmpLogSlotCount));
        var blockTraceOffset = Align(readLogOffset + sizeof(int) + (readLogCapacity * Unsafe.SizeOf<FuzzInputRead>()));
        var symbolicOffset = Align(blockTraceOffset + blockTraceSize);
        var symbolicSize = symbolicNodeCapacity > 0 ? SymbolicTraceHeader.GetRegionSize(symbolicNodeCapacity, symbolicBranchCapacity) : 0;
        var totalSize = Align(symbolicOffset + symbolicSize);

        var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        stream.SetLength(totalSize);
        var file = MemoryMappedFile.CreateFromFile(stream, mapName: null, totalSize, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        var view = file.CreateViewAccessor(0, totalSize, MemoryMappedFileAccess.ReadWrite);
        var memory = new SharedMemory(path, file, view);
        new Span<byte>(memory._pointer, totalSize).Clear();

        var header = memory.Header;
        header->Magic = SharedMemoryHeader.ExpectedMagic;
        header->Version = SharedMemoryHeader.CurrentVersion;
        header->TotalSize = totalSize;
        header->InputOffset = inputOffset;
        header->InputCapacity = inputCapacity;
        header->CoverageOffset = coverageOffset;
        header->CoverageSize = coverageSize;
        header->CmpLogOffset = cmpLogOffset;
        header->CmpLogSlotCount = cmpLogSlotCount;
        header->ReadLogOffset = readLogOffset;
        header->ReadLogCapacity = readLogCapacity;
        header->BlockTraceOffset = blockTraceSize > 0 ? blockTraceOffset : 0;
        header->BlockTraceSize = blockTraceSize;
        header->SymbolicOffset = symbolicSize > 0 ? symbolicOffset : 0;
        header->SymbolicSize = symbolicSize;
        if (symbolicSize > 0)
        {
            SymbolicTraceHeader.Initialize(memory._pointer + symbolicOffset, symbolicNodeCapacity, symbolicBranchCapacity);
        }

        CmpLogHeader.Initialize(memory._pointer + cmpLogOffset, cmpLogSlotCount);
        return memory;
    }

    /// <summary>Opens a shared memory file created by <see cref="Create"/>. Used by the agent.</summary>
    public static SharedMemory Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var file = MemoryMappedFile.CreateFromFile(stream, mapName: null, capacity: 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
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

    private static int Align(int value) => (value + Alignment - 1) & ~(Alignment - 1);
}
