using System.Buffers.Binary;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

public sealed class CustomMutatorTests : IDisposable
{
    private static readonly string SamplesPath = typeof(MutatorTargets).Assembly.Location;
    private readonly string _directory = Directory.CreateTempSubdirectory("fuzz-mutator-").FullName;
    private readonly List<string> _log = [];

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static AgentProcess Start(string target) => AgentProcess.Start(new AgentProcessOptions
    {
        TargetAssemblyPath = SamplesPath,
        TargetName = "MutatorTargets." + target,
        Timeout = TimeSpan.FromSeconds(10),
    });

    private static bool IsSigned(ReadOnlySpan<byte> data) => ChecksumMutator.IsSigned(data);

    private FuzzerOptions CreateOptions(string target, long maxExecutions, bool autoConcolic = true) => new()
    {
        AutoConcolic = autoConcolic,
        TargetAssemblyPath = CopySamples(),
        TargetName = "MutatorTargets." + target,
        OutputDirectory = Path.Combine(_directory, "output"),
        MaxExecutions = maxExecutions,
        MaxTime = TimeSpan.FromMinutes(3),
        Seed = 1,
        StopOnFirstCrash = true,
        Log = line =>
        {
            lock (_log)
            {
                _log.Add(line);
                TestContext.Current.TestOutputHelper?.WriteLine(line);
            }
        },
    };

    private string CopySamples()
    {
        // Copy the samples alone, so only them are instrumented
        var targetDirectory = Path.Combine(_directory, "target");
        var path = Path.Combine(targetDirectory, Path.GetFileName(SamplesPath));
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(targetDirectory);
            File.Copy(SamplesPath, path);
            File.Copy(Path.ChangeExtension(SamplesPath, ".pdb"), Path.ChangeExtension(path, ".pdb"));
        }

        return path;
    }

    [Fact]
    public void TargetInfo_DescribesTheMutator()
    {
        using var agent = Start(nameof(MutatorTargets.ChecksumWithMutator));
        Assert.Equal(typeof(ChecksumMutator).FullName, agent.TargetInfo.CustomMutator);
        Assert.Equal(0.5, agent.TargetInfo.CustomMutatorProbability);
        Assert.True(agent.TargetInfo.CustomCrossOver);

        using var other = Start(nameof(MutatorTargets.Checksum));
        Assert.Null(other.TargetInfo.CustomMutator);
        Assert.False(other.TargetInfo.CustomCrossOver);
    }

    [Fact]
    public void RunMutated_WritesTheMutatedInput()
    {
        using var agent = Start(nameof(MutatorTargets.ChecksumWithMutator));
        var input = "hello"u8.ToArray();
        for (var seed = 0; seed < 20; seed++)
        {
            var result = agent.RunMutated(input, maxSize: 32, seed);
            Assert.Equal(ExecutionStatus.Success, result.Status);
            var mutated = agent.Memory.Input.ToArray();
            Assert.True(IsSigned(mutated));
            Assert.InRange(mutated.Length, 4, 32);
            input = mutated;
        }

        // The same seed gives the same mutation
        agent.RunMutated("abc"u8, 32, seed: 42);
        var first = agent.Memory.Input.ToArray();
        agent.RunMutated("abc"u8, 32, seed: 42);
        Assert.Equal(first, agent.Memory.Input.ToArray());
    }

    [Fact]
    public void RunMutated_CrossOver_CombinesTheInputs()
    {
        using var agent = Start(nameof(MutatorTargets.ChecksumWithMutator));
        var a = Sign("aaaaaaaa"u8);
        var b = Sign("bbbbbbbb"u8);
        var seen = false;
        for (var seed = 0; seed < 20 && !seen; seed++)
        {
            Assert.Equal(ExecutionStatus.Success, agent.RunMutated(a, 64, seed, b, crossOver: true).Status);
            var result = agent.Memory.Input.ToArray();
            Assert.True(IsSigned(result));
            seen = result.AsSpan(0, result.Length - 4).Contains((byte)'b');
        }

        Assert.True(seen, "The cross-over must take bytes from the second input");

        static byte[] Sign(ReadOnlySpan<byte> payload)
        {
            var result = new byte[payload.Length + 4];
            payload.CopyTo(result);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(payload.Length), ChecksumMutator.Sign(payload));
            return result;
        }
    }

    [Fact]
    public void RunMutated_CrashOfTheTarget_ReportsTheMutatedInput()
    {
        using var agent = Start(nameof(MutatorTargets.ChecksumOnlyMutator));
        var input = "BUG"u8.ToArray();
        for (var seed = 0; seed < 10_000; seed++)
        {
            var result = agent.RunMutated(input, 16, seed);
            if (result.IsCrash)
            {
                Assert.Equal("Found the bug behind the checksum", result.Crash!.Message);
                var crashing = agent.Memory.Input.ToArray();
                Assert.True(IsSigned(crashing));
                Assert.True(crashing.AsSpan().StartsWith("BUG"u8));

                // The input in the shared memory is the one that crashed
                Assert.True(agent.Run(crashing).IsCrash);
                return;
            }
        }

        Assert.Fail("The mutator never kept the payload");
    }

    [Theory]
    [InlineData(nameof(MutatorTargets.MutatorThrows), "The mutator is broken")]
    [InlineData(nameof(MutatorTargets.MutatorInvalidSize), "the size must be between 0 and 16")]
    [InlineData(nameof(MutatorTargets.MutatorFailFast), "The custom mutator crashed the process")]
    public void RunMutated_MutatorFails_IsReported(string target, string expectedMessage)
    {
        using var agent = Start(target);
        var result = agent.RunMutated("abc"u8, 16, seed: 1);
        Assert.Equal(ExecutionStatus.MutatorError, result.Status);
        Assert.False(result.IsCrash);
        Assert.Contains(expectedMessage, result.MutatorError, StringComparison.Ordinal);

        // The agent can still run inputs
        Assert.Equal(ExecutionStatus.Success, agent.Run("abc"u8).Status);
    }

    [Fact]
    public void Fuzzer_WithMutator_FindsTheBugBehindTheChecksum()
    {
        var result = Fuzzer.Run(CreateOptions(nameof(MutatorTargets.ChecksumWithMutator), maxExecutions: 2_000_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);
        var crash = Assert.Single(result.Crashes);
        Assert.Equal("Found the bug behind the checksum", crash.Crash.Message);
        Assert.True(IsSigned(crash.Input));
        Assert.Contains(_log, line => line.StartsWith("INFO: Custom mutator: " + typeof(ChecksumMutator).FullName, StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("NEW", StringComparison.Ordinal) && line.Contains("Custom", StringComparison.Ordinal));
    }

    [Fact]
    public void Fuzzer_OnlyMutator_UsesTheCrossOver()
    {
        var result = Fuzzer.Run(CreateOptions(nameof(MutatorTargets.ChecksumOnlyMutator), maxExecutions: 2_000_000), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.Crash, result.StopReason);

        // Only the custom mutations are in the sequences of the new inputs
        // "MS: <count> <sequence>" (the other stages, e.g. "MS: I2S", have no count)
        var sequences = _log.Select(line => System.Text.RegularExpressions.Regex.Match(line, @" MS: [0-9]+ (\S+)$"))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToList();
        Assert.NotEmpty(sequences);
        Assert.All(sequences.SelectMany(s => s.Split('-')), name => Assert.StartsWith("Custom", name, StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("CustomCrossOver", StringComparison.Ordinal));
    }

    [Fact]
    public void Fuzzer_WithoutMutator_DoesNotFindTheBug()
    {
        // Without concolic execution: it is about the mutations, and the solver could find the checksum
        var result = Fuzzer.Run(CreateOptions(nameof(MutatorTargets.Checksum), maxExecutions: 100_000, autoConcolic: false), TestContext.Current.CancellationToken);
        Assert.Equal(FuzzerStopReason.MaxExecutions, result.StopReason);
        Assert.Empty(result.Crashes);
    }

    [Fact]
    public void Fuzzer_MutatorThrows_Stops()
    {
        var exception = Assert.Throws<FuzzerException>(() => Fuzzer.Run(CreateOptions(nameof(MutatorTargets.MutatorThrows), maxExecutions: 1000), TestContext.Current.CancellationToken));
        Assert.Contains("The custom mutator 'Samples.Targets.ThrowingMutator' failed", exception.Message, StringComparison.Ordinal);
        Assert.Contains("The mutator is broken", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_NoAttribute_ReturnsNull()
    {
        Assert.Null(CustomMutator.Create(Descriptor(typeof(MutatorTestTargets), nameof(MutatorTestTargets.NoMutator))));
    }

    [Fact]
    public void Create_AttributeOnTheClass_AppliesToTheTargets()
    {
        var mutator = CustomMutator.Create(Descriptor(typeof(ClassMutatorTargets), nameof(ClassMutatorTargets.Target)));
        Assert.NotNull(mutator);
        Assert.Equal(typeof(AppendMutator), mutator.Attribute.MutatorType);
        Assert.False(mutator.SupportsCrossOver);

        // The attribute of the method wins
        var methodMutator = CustomMutator.Create(Descriptor(typeof(ClassMutatorTargets), nameof(ClassMutatorTargets.Overridden)));
        Assert.Equal(typeof(AppendOtherMutator), methodMutator!.Attribute.MutatorType);
        Assert.True(methodMutator.SupportsCrossOver);
    }

    [Theory]
    [InlineData(nameof(MutatorTestTargets.NotAMutator), "must be a class implementing IFuzzMutator")]
    [InlineData(nameof(MutatorTestTargets.NoConstructor), "must have a public parameterless constructor")]
    [InlineData(nameof(MutatorTestTargets.InvalidProbability), "must be between 0 and 1")]
    [InlineData(nameof(MutatorTestTargets.ThrowingConstructor), "The constructor of the mutator")]
    public void Create_InvalidMutator_Throws(string method, string expectedMessage)
    {
        var exception = Assert.Throws<FuzzTargetException>(() => CustomMutator.Create(Descriptor(typeof(MutatorTestTargets), method)));
        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutate_CrossOverNotImplemented_Mutates()
    {
        var mutator = CustomMutator.Create(Descriptor(typeof(ClassMutatorTargets), nameof(ClassMutatorTargets.Target)))!;
        var buffer = new byte[8];
        "ab"u8.CopyTo(buffer);
        var size = mutator.Mutate(buffer, 2, 8, "zz"u8, crossOver: true, seed: 1);
        Assert.Equal("ab!"u8.ToArray(), buffer[..size]);
    }

    [Fact]
    public void Mutate_CrossOverReturnsMinusOne_Mutates()
    {
        var mutator = CustomMutator.Create(Descriptor(typeof(ClassMutatorTargets), nameof(ClassMutatorTargets.Overridden)))!;
        var buffer = new byte[8];
        "ab"u8.CopyTo(buffer);

        // The cross-over declines empty inputs: the input is unchanged, then mutated
        var size = mutator.Mutate(buffer, 2, 8, [], crossOver: true, seed: 1);
        Assert.Equal("ab?"u8.ToArray(), buffer[..size]);

        size = mutator.Mutate(buffer, 2, 8, "zz"u8, crossOver: true, seed: 1);
        Assert.Equal("abzz"u8.ToArray(), buffer[..size]);
    }

    private static FuzzTargetDescriptor Descriptor(Type type, string method) => FuzzTargetDescriptor.FromMethod(type.GetMethod(method)!);
}

public static class MutatorTestTargets
{
    [FuzzTarget]
    public static void NoMutator(ReadOnlySpan<byte> data)
    {
    }

    [FuzzTarget]
    [FuzzMutator(typeof(string))]
    public static void NotAMutator(ReadOnlySpan<byte> data)
    {
    }

    [FuzzTarget]
    [FuzzMutator(typeof(NoConstructorMutator))]
    public static void NoConstructor(ReadOnlySpan<byte> data)
    {
    }

    [FuzzTarget]
    [FuzzMutator(typeof(AppendMutator), Probability = 2)]
    public static void InvalidProbability(ReadOnlySpan<byte> data)
    {
    }

    [FuzzTarget]
    [FuzzMutator(typeof(ThrowingConstructorMutator))]
    public static void ThrowingConstructor(ReadOnlySpan<byte> data)
    {
    }
}

[FuzzMutator(typeof(AppendMutator))]
public static class ClassMutatorTargets
{
    [FuzzTarget]
    public static void Target(ReadOnlySpan<byte> data)
    {
    }

    [FuzzTarget]
    [FuzzMutator(typeof(AppendOtherMutator))]
    public static void Overridden(ReadOnlySpan<byte> data)
    {
    }
}

/// <summary>Appends '!'.</summary>
public sealed class AppendMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        data[size] = (byte)'!';
        return size + 1;
    }
}

/// <summary>Appends '?'; the cross-over appends the second input, and declines an empty one.</summary>
public sealed class AppendOtherMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        data[size] = (byte)'?';
        return size + 1;
    }

    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random)
    {
        if (data2.IsEmpty)
            return -1;

        data1.CopyTo(output);
        data2.CopyTo(output[data1.Length..]);
        return data1.Length + data2.Length;
    }
}

public sealed class NoConstructorMutator : IFuzzMutator
{
    public NoConstructorMutator(int value)
    {
        _ = value;
    }

    public int Mutate(Span<byte> data, int size, int maxSize, Random random) => size;
}

public sealed class ThrowingConstructorMutator : IFuzzMutator
{
    public ThrowingConstructorMutator() => throw new InvalidOperationException("Broken");

    public int Mutate(Span<byte> data, int size, int maxSize, Random random) => size;
}
