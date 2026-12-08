using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>The operation of a <see cref="SymbolicNode"/>.</summary>
public enum SymbolicOp : byte
{
    None = 0,

    /// <summary>
    /// A value read from the input: <see cref="SymbolicNode.Value"/> is the index of the read in the read log and
    /// <see cref="SymbolicNode.Left"/> the index of the byte in the read (-1 for the whole value).
    /// </summary>
    Variable,

    /// <summary><see cref="SymbolicNode.Value"/> truncated to <see cref="SymbolicNode.Width"/> bits.</summary>
    Constant,

    Neg,
    Not,
    Add,
    Sub,
    Mul,
    DivSigned,
    DivUnsigned,
    RemSigned,
    RemUnsigned,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRightSigned,
    ShiftRightUnsigned,

    /// <summary>Zero extension of <see cref="SymbolicNode.Left"/> to <see cref="SymbolicNode.Width"/> bits.</summary>
    ZeroExtend,

    /// <summary>Sign extension of <see cref="SymbolicNode.Left"/> to <see cref="SymbolicNode.Width"/> bits.</summary>
    SignExtend,

    /// <summary>The low <see cref="SymbolicNode.Width"/> bits of <see cref="SymbolicNode.Left"/>.</summary>
    Truncate,

    /// <summary>1 if <c>Left Comparison Right</c>, otherwise 0 (32 bits).</summary>
    Compare,

    /// <summary>
    /// A number parsed from the decimal digits of a string read from the input (<c>int.Parse</c>): <see cref="SymbolicNode.Value"/>
    /// is the index of the read, <see cref="SymbolicNode.Left"/> the index of the first digit in the string that the read
    /// returned, and <see cref="SymbolicNode.Right"/> the number of digits. A solution is written as decimal text.
    /// </summary>
    ParsedNumber,
}

/// <summary>A comparison of a <see cref="SymbolicOp.Compare"/> node. The values match the solver's comparison operators.</summary>
public enum SymbolicComparison : byte
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThanUnsigned,
    LessThanOrEqualUnsigned,
    GreaterThanUnsigned,
    GreaterThanOrEqualUnsigned,
}

/// <summary>A node of a symbolic expression. Node 0 means "no expression" (a concrete value).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SymbolicNode
{
    public SymbolicOp Op;

    /// <summary>Width of the value in bits (1 to 64).</summary>
    public byte Width;

    public SymbolicComparison Comparison;

    public byte Reserved0;

    /// <summary>First operand (node index), or the byte index for a <see cref="SymbolicOp.Variable"/>.</summary>
    public int Left;

    /// <summary>Second operand (node index).</summary>
    public int Right;

    public int Reserved1;

    /// <summary>The value of a constant, or the read index of a variable.</summary>
    public long Value;
}

public enum SymbolicBranchKind : byte
{
    /// <summary>A conditional branch: <see cref="SymbolicBranch.Outcome"/> is 1 when the condition is true.</summary>
    /// <remarks>When the node is a <see cref="SymbolicOp.Compare"/> node, the condition is the comparison; otherwise it is <c>node != 0</c>.</remarks>
    Condition,

    /// <summary>A switch on the node: <see cref="SymbolicBranch.Outcome"/> is the case taken, or -1 for the default case.</summary>
    Switch,
}

/// <summary>A branch whose condition depends on the input, in the order of execution.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SymbolicBranch
{
    public int Site;
    public int Node;
    public int Outcome;
    public int CaseCount;
    public SymbolicBranchKind Kind;
    public byte Reserved0;
    public short Reserved1;
}

/// <summary>
/// Header of the symbolic trace region of the shared memory, followed by the nodes and the branches.
/// Written by <see cref="Symbolic"/> during an execution of a target instrumented for concolic execution.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct SymbolicTraceHeader
{
    public int NodeCapacity;
    public int NodeCount;
    public int BranchCapacity;
    public int BranchCount;

    /// <summary>1 when nodes or branches were dropped because the region is full.</summary>
    public int Overflow;

    public int Reserved0;
    public long Reserved1;

    public static int GetRegionSize(int nodeCapacity, int branchCapacity) => sizeof(SymbolicTraceHeader) + (nodeCapacity * sizeof(SymbolicNode)) + (branchCapacity * sizeof(SymbolicBranch));

    /// <summary>Initializes a region of <see cref="GetRegionSize"/> bytes.</summary>
    public static void Initialize(byte* region, int nodeCapacity, int branchCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nodeCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(branchCapacity);
        var header = (SymbolicTraceHeader*)region;
        *header = default;
        header->NodeCapacity = nodeCapacity;
        header->BranchCapacity = branchCapacity;
        Reset(header);
    }

    public static void Reset(SymbolicTraceHeader* header)
    {
        header->NodeCount = 1; // Node 0 is "no expression"
        header->BranchCount = 0;
        header->Overflow = 0;
        Nodes(header)[0] = default;
    }

    public static SymbolicNode* Nodes(SymbolicTraceHeader* header) => (SymbolicNode*)((byte*)header + sizeof(SymbolicTraceHeader));

    public static SymbolicBranch* Branches(SymbolicTraceHeader* header) => (SymbolicBranch*)(Nodes(header) + header->NodeCapacity);

    /// <summary>The nodes written so far, node 0 included.</summary>
    public static ReadOnlySpan<SymbolicNode> GetNodes(SymbolicTraceHeader* header) => new(Nodes(header), Math.Clamp(header->NodeCount, 0, header->NodeCapacity));

    /// <summary>The branches written so far.</summary>
    public static ReadOnlySpan<SymbolicBranch> GetBranches(SymbolicTraceHeader* header) => new(Branches(header), Math.Clamp(header->BranchCount, 0, header->BranchCapacity));
}
