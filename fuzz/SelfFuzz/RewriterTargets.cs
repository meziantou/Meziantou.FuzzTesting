using System.Reflection.Metadata;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Instrumentation;
using Meziantou.FuzzTesting.Metadata;
using Meziantou.FuzzTesting.Metadata.IL;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

/// <summary>A generated program does the same before and after it is rewritten.</summary>
public static class RewriterTargets
{
    /// <summary>The encoder of the method bodies, with code that does nothing inserted between the instructions.</summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(Programs))]
    public static void Rewrite(FuzzInput input)
    {
        var arguments = ReadArguments(input);
        var padding = input.ReadBytes(16);
        var (image, text) = IlProgram.Generate(input);
        var expected = RunOriginal(image, arguments, text);
        var rewritten = Transform(image, (source, destination) =>
        {
            var options = new RewriterOptions { Handler = padding.Length == 0 ? null : new PaddingHandler(padding) };
            AssemblyRewriter.Rewrite(source, destination, options);
        });

        AssertSame(expected, IlProgramRunner.Run(rewritten, arguments), text);
    }

    /// <summary>The coverage, the comparisons and the state transitions.</summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(Programs))]
    public static void Instrument(FuzzInput input)
    {
        var arguments = ReadArguments(input);
        var flags = input.ReadByte();
        var (image, text) = IlProgram.Generate(input);
        var expected = RunOriginal(image, arguments, text);
        var options = new InstrumentationOptions
        {
            InstrumentComparisons = (flags & 3) != 3,
            InstrumentStates = (flags & 0xC) != 0xC,
            TraceBlocks = (flags & 0x10) != 0,
            WriteMap = false,
        };
        var instrumented = Transform(image, (source, destination) => Instrument(source, destination, options));

        CmpLogTable.Reset();
        AssertSame(expected, IlProgramRunner.Run(instrumented, arguments), text);
    }

    /// <summary>The concolic execution. The conditions of the recorded path are also true for the arguments.</summary>
    [FuzzTarget(MaxLength = 1024)]
    [FuzzSeedSource(nameof(Programs))]
    public static void InstrumentSymbolic(FuzzInput input)
    {
        var arguments = ReadArguments(input);
        var (image, text) = IlProgram.Generate(input);
        var expected = RunOriginal(image, arguments, text);
        var instrumented = Transform(image, (source, destination) => Instrument(source, destination, new InstrumentationOptions { Symbolic = true, WriteMap = false }));

        // The int and the long are the input of the concolic execution
        var data = new byte[sizeof(int) + sizeof(long)];
        BitConverter.TryWriteBytes(data, arguments.Int32);
        BitConverter.TryWriteBytes(data.AsSpan(sizeof(int)), arguments.Int64);
        var reads = new[] { new FuzzInputRead(0, sizeof(int), FuzzInputReadKind.Int32), new FuzzInputRead(sizeof(int), sizeof(long), FuzzInputReadKind.Int64) };

        IlProgramResult actual;
        ConcolicTrace trace;
        ConcolicTargets.BeginExecution();
        try
        {
            int[] nodes = [Symbolic.CreateInputValue(0, 32, signed: true, 32), Symbolic.CreateInputValue(1, 64, signed: true, 64), 0, 0];
            actual = IlProgramRunner.Run(instrumented, arguments, nodes);
            trace = ConcolicTargets.ReadTrace();
        }
        finally
        {
            Symbolic.EndExecution();
        }

        AssertSame(expected, actual, text);
        if (trace.Overflow)
            return;

        foreach (var target in new ConcolicExplorer().GetTargets(trace, data, reads))
        {
            ConcolicTargets.AssertConstraints(target, text);
        }
    }

    /// <summary>Random programs: long ones, as most of them end early.</summary>
    public static IEnumerable<byte[]> Programs()
    {
        var random = new Random(42);
        for (var i = 0; i < 60; i++)
        {
            var data = new byte[random.Next(64, 800)];
            random.NextBytes(data);
            yield return data;
        }
    }

    private static IlProgramArguments ReadArguments(FuzzInput input)
        => new(input.ReadInt32(), input.ReadInt64(), input.ReadInt16() / 4.0, input.ReadString(maxLength: 8));

    private static void Instrument(string source, string destination, InstrumentationOptions options)
    {
        if (!new AssemblyInstrumenter().InstrumentAssembly(source, destination, options).IsInstrumented)
            throw new InvalidOperationException("The assembly isn't instrumented");
    }

    private static IlProgramResult RunOriginal(byte[] image, IlProgramArguments arguments, string text)
    {
        try
        {
            return IlProgramRunner.Run(image, arguments);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"The generated program is not valid, this is a bug of the generator: {ex.Message}\n{text}", ex);
        }
    }

    private static void AssertSame(IlProgramResult expected, IlProgramResult actual, string text)
    {
        if (expected != actual)
            throw new InvalidOperationException($"The rewritten program gives {actual} instead of {expected}\n{text}");
    }

    private static byte[] Transform(byte[] image, Action<string, string> transform)
    {
        var directory = Directory.CreateTempSubdirectory("SelfFuzz-");
        try
        {
            var source = Path.Combine(directory.FullName, IlProgram.AssemblyName + ".dll");
            var destination = Path.Combine(directory.FullName, "rewritten.dll");
            File.WriteAllBytes(source, image);
            transform(source, destination);
            return File.ReadAllBytes(destination);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Inserts code that does nothing. The branches get longer, and the instructions after them move.</summary>
    private sealed class PaddingHandler(byte[] choices) : IAssemblyRewriteHandler
    {
        private int _index;

        public void OnModule(RewriteContext context)
        {
        }

        public void OnMethodBody(RewriteContext context, ILMethodBody body)
        {
            var local = -1;
            ILInstruction? previous = null;
            foreach (var instruction in body.Instructions.ToArray())
            {
                var choice = choices[_index++ % choices.Length];
                var code = new ILInstruction[1 << (choice >> 5)]; // 1 to 128 instructions
                for (var i = 0; i < code.Length; i++)
                {
                    code[i] = ILInstruction.Create(ILOpCode.Nop);
                }

                if (code.Length >= 2 && (choice & 0x10) != 0)
                {
                    local = local < 0 ? body.AddLocal(type => type.Int64()) : local;
                    code[0] = ILInstruction.Create(ILOpCode.Ldc_i8, long.MaxValue);
                    code[1] = ILInstruction.StoreLocal(local);
                }

                switch (choice & 0xF)
                {
                    case < 5:
                        body.InsertBefore(instruction, code);
                        break;

                    // The code would be unreachable after a branch, with an unknown stack
                    case 5 when previous is { Info.EndsBlock: false }:
                        body.InsertBefore(instruction, redirectReferences: false, code);
                        break;
                    case 6 when !instruction.Info.EndsBlock:
                        body.InsertAfter(instruction, code);
                        break;
                }

                previous = instruction;
            }
        }
    }
}
