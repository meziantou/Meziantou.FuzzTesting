using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Meziantou.FuzzTesting.Metadata.IL;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>Called by the instrumented code. It lives in the test assembly: the rewritten assemblies reference it.</summary>
public static class Probe
{
    private static long s_count;

    public static long Count => Interlocked.Read(ref s_count);

    public static void Hit(int id) => Interlocked.Increment(ref s_count);
}

internal enum ProbeKind
{
    /// <summary><c>nop</c></summary>
    Nop,

    /// <summary><c>ldc.i4 id; call Probe.Hit</c></summary>
    Call,

    /// <summary><c>ldc.i4 id; stloc new; ldloc new; call Probe.Hit</c>: also extends the local signature.</summary>
    CallThroughLocal,
}

/// <summary>Inserts a probe before every basic block start, and records where, so the result can be checked.</summary>
internal sealed class ProbeInserter(ProbeKind kind) : IAssemblyRewriteHandler
{
    private int _nextId;
    private int _hitToken;

    public ProbeKind Kind => kind;

    /// <summary>Method token → original offsets of the instructions that got a probe.</summary>
    public Dictionary<int, HashSet<int>> Probed { get; } = [];

    /// <summary>Method token → index of the local added to the body.</summary>
    public Dictionary<int, int> AddedLocals { get; } = [];

    public int ProbeCount { get; private set; }

    public int HitToken => _hitToken;

    public void OnModule(RewriteContext context)
    {
        if (kind == ProbeKind.Nop)
            return;

        var testAssembly = typeof(Probe).Assembly.GetName();
        var assemblyReference = context.AddAssemblyReference(testAssembly.Name!, testAssembly.Version!);
        var type = context.AddTypeReference(assemblyReference, typeof(Probe).Namespace, nameof(Probe));
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature().Parameters(1, returnType => returnType.Void(), parameters => parameters.AddParameter().Type().Int32());
        _hitToken = MetadataTokens.GetToken(context.AddMemberReference(type, nameof(Probe.Hit), signature));
    }

    public void OnMethodBody(RewriteContext context, ILMethodBody body)
    {
        var token = MetadataTokens.GetToken(body.Method);
        var local = -1;
        if (kind == ProbeKind.CallThroughLocal)
        {
            local = body.AddLocal(encoder => encoder.Int32());
            AddedLocals[token] = local;
        }

        var probed = new HashSet<int>();
        Probed[token] = probed;
        var instructions = body.Instructions;
        foreach (var start in body.GetBasicBlockStarts())
        {
            // "tail. call" must be immediately followed by ret
            var index = instructions.IndexOf(start);
            if (index >= 2 && instructions[index - 2].OpCode == ILOpCode.Tail)
                continue;

            body.InsertBefore(start, Create(Interlocked.Increment(ref _nextId), local));
            probed.Add(start.OriginalOffset);
            ProbeCount++;
        }
    }

    /// <summary>Opcodes of one probe (to recognize it in the rewritten body).</summary>
    public ILOpCode[] Pattern => kind switch
    {
        ProbeKind.Nop => [ILOpCode.Nop],
        ProbeKind.Call => [ILOpCode.Ldc_i4, ILOpCode.Call],
        _ => [ILOpCode.Ldc_i4, ILOpCode.Stloc, ILOpCode.Ldloc, ILOpCode.Call],
    };

    private ILInstruction[] Create(int id, int local) => kind switch
    {
        ProbeKind.Nop => [ILInstruction.Create(ILOpCode.Nop)],
        ProbeKind.Call => [ILInstruction.Create(ILOpCode.Ldc_i4, id), ILInstruction.Create(ILOpCode.Call, _hitToken)],

        // Long forms on purpose: the pattern is easy to recognize and the local index may be > 255
        _ => [ILInstruction.Create(ILOpCode.Ldc_i4, id), ILInstruction.Create(ILOpCode.Stloc, local), ILInstruction.Create(ILOpCode.Ldloc, local), ILInstruction.Create(ILOpCode.Call, _hitToken)],
    };
}
