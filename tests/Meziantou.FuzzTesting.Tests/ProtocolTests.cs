using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Tests;

public sealed unsafe class ProtocolTests
{
    [Fact]
    public void Messages_RoundTrip()
    {
        using var stream = new MemoryStream();
        var writer = new ProtocolStream(stream);
        writer.Write(MessageType.Wake);
        writer.WriteReport(MessageType.Done, new ExecutionReport { Outcome = ExecutionOutcome.Exception, ElapsedTicks = 123, AllocatedBytes = 456, ExceptionType = "T", ExceptionMessage = "M", StackTrace = "S" });
        writer.WriteReport(MessageType.Done, new ExecutionReport { Outcome = ExecutionOutcome.Success });
        writer.WriteString(MessageType.Error, "error é");
        writer.WriteReady(new FuzzTargetInfo { Name = "N", FullName = "F", TimeoutMs = 5, IgnoredExceptions = ["X"] });
        writer.Write(MessageType.Exit);

        stream.Position = 0;
        var reader = new ProtocolStream(stream);

        var wake = reader.Read()!.Value;
        Assert.Equal(MessageType.Wake, wake.Type);
        Assert.Empty(wake.Payload);

        var report = reader.Read()!.Value.GetReport();
        Assert.Equal(ExecutionOutcome.Exception, report.Outcome);
        Assert.Equal(123, report.ElapsedTicks);
        Assert.Equal(456, report.AllocatedBytes);
        Assert.Equal("T", report.ExceptionType);
        Assert.Equal("M", report.ExceptionMessage);
        Assert.Equal("S", report.StackTrace);

        var success = reader.Read()!.Value.GetReport();
        Assert.Equal(ExecutionOutcome.Success, success.Outcome);
        Assert.Null(success.ExceptionType);

        Assert.Equal("error é", reader.Read()!.Value.GetString());

        var info = reader.Read()!.Value.GetTargetInfo();
        Assert.Equal("N", info.Name);
        Assert.Equal(5, info.TimeoutMs);
        Assert.Equal(["X"], info.IgnoredExceptions);

        Assert.Equal(MessageType.Exit, reader.Read()!.Value.Type);
        Assert.Null(reader.Read());
    }

    [Fact]
    public void Read_TruncatedMessage_ReturnsNull()
    {
        using var stream = new MemoryStream([10, 0, 0, 0, 3, 1, 2]);
        Assert.Null(new ProtocolStream(stream).Read());
    }

    [Fact]
    public void Read_InvalidLength_Throws()
    {
        using var stream = new MemoryStream([0xFF, 0xFF, 0xFF, 0xFF, 3]);
        Assert.Throws<InvalidDataException>(() => new ProtocolStream(stream).Read());
    }

    [Fact]
    public void SharedMemory_CreateAndOpen()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".shm");
        try
        {
            using var engine = SharedMemory.Create(path, inputCapacity: 100, coverageSize: 1024, cmpLogSlotCount: 16, readLogCapacity: 4);
            using var agent = SharedMemory.Open(path);

            engine.SetInput([1, 2, 3]);
            Assert.Equal([1, 2, 3], agent.Input.ToArray());
            Assert.Equal(100, agent.InputCapacity);
            Assert.Throws<ArgumentException>(() => engine.SetInput(new byte[101]));

            agent.Coverage[10] = 5;
            Assert.Equal(5, engine.Coverage[10]);
            Assert.Equal(1024 + FuzzRuntime.DefaultExtraFeatureSize, engine.Coverage.Length);
            Assert.Equal(1024, engine.EdgeMapSize);

            Assert.Equal(16, engine.CmpLog->SlotCount);
            Assert.Equal(CmpLogHeader.DefaultHistoryLength, agent.CmpLog->HistoryLength);

            agent.SetReadLog([new FuzzInputRead(0, 4, FuzzInputReadKind.Int32), new FuzzInputRead(4, 1, FuzzInputReadKind.Boolean)]);
            Assert.Equal([new FuzzInputRead(0, 4, FuzzInputReadKind.Int32), new FuzzInputRead(4, 1, FuzzInputReadKind.Boolean)], engine.ReadLog.ToArray());

            // Reads beyond the capacity are dropped
            agent.SetReadLog(Enumerable.Range(0, 10).Select(i => new FuzzInputRead(i, 1, FuzzInputReadKind.Byte)).ToArray());
            Assert.Equal(4, engine.ReadLog.Length);

            // No block trace by default
            Assert.Equal(0, engine.BlockTrace.Length);

            // The second input of the cross-over doesn't overlap the input
            engine.SetSecondaryInput([7, 8]);
            Assert.Equal([7, 8], agent.SecondaryInput.ToArray());
            Assert.Equal([1, 2, 3], agent.Input.ToArray());
            Assert.Throws<ArgumentException>(() => engine.SetSecondaryInput(new byte[101]));

            // The control block is shared, on its own cache lines
            engine.Control->RequestSequence = 12;
            agent.Control->ResponseSequence = 34;
            Assert.Equal(12, agent.Control->RequestSequence);
            Assert.Equal(34, engine.Control->ResponseSequence);
            Assert.Equal(0, (nint)engine.Control % 64);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExecutionControl_SpinUntil()
    {
        long sequence = 5;
        Assert.True(ExecutionControl.SpinUntil(ref sequence, 5, spinMicroseconds: 0));
        Assert.False(ExecutionControl.SpinUntil(ref sequence, 6, spinMicroseconds: 0));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(ExecutionControl.SpinUntil(ref sequence, 6, spinMicroseconds: 2000));
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(2));
    }

    [Fact]
    public void SharedMemory_OpenInvalidFile_Throws()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[4096]);
            Assert.Throws<InvalidOperationException>(() => SharedMemory.Open(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SharedMemory_DeleteUnusedFiles_DeletesTheFilesNoProcessHasOpen()
    {
        var directory = Directory.CreateTempSubdirectory("mzfz-tests-").FullName;
        try
        {
            static string GetPath(string directory, string name) => Path.Combine(directory, SharedMemory.AgentFilePrefix + name + SharedMemory.AgentFileExtension);

            // The file of an engine that was killed: nobody has it open
            SharedMemory.Create(GetPath(directory, "killed"), inputCapacity: 100).Dispose();

            // The files of a running engine, and of an agent whose engine closed the file
            using var engine = SharedMemory.Create(GetPath(directory, "engine"), inputCapacity: 100);
            SharedMemory.Create(GetPath(directory, "agent"), inputCapacity: 100).Dispose();
            using var agent = SharedMemory.Open(GetPath(directory, "agent"));

            // Not a file of an agent
            var other = Path.Combine(directory, "other.shm");
            File.WriteAllBytes(other, [1]);

            Assert.Equal(1, SharedMemory.DeleteUnusedFiles(directory));
            Assert.False(File.Exists(GetPath(directory, "killed")));
            Assert.True(File.Exists(GetPath(directory, "engine")));
            Assert.True(File.Exists(GetPath(directory, "agent")));
            Assert.True(File.Exists(other));

            // The files in use are still usable
            engine.SetInput([1, 2]);
            Assert.Equal([1, 2], engine.Input.ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SharedMemory_CoverageSizeMustBePowerOfTwo()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SharedMemory.Create(Path.Combine(Path.GetTempPath(), "x.shm"), 10, coverageSize: 1000));
    }

    [Fact]
    public void SharedMemory_BlockTrace()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".shm");
        try
        {
            using (var engine = SharedMemory.Create(path, inputCapacity: 100, blockTraceSize: 4096))
            using (var agent = SharedMemory.Open(path))
            {
                Assert.Equal(4096, agent.BlockTrace.Length);
                agent.BlockTrace[4095] = 0x80;
                Assert.Equal(0x80, engine.BlockTrace[4095]);
                Assert.True(engine.Header->BlockTraceOffset >= engine.Header->ReadLogOffset);
                Assert.Equal(engine.Header->TotalSize, new FileInfo(path).Length);
            }

            Assert.Throws<ArgumentOutOfRangeException>(() => SharedMemory.Create(path, 10, blockTraceSize: 1000));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
