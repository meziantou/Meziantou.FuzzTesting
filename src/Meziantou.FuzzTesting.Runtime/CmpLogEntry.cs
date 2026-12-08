using System.Runtime.InteropServices;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>One recorded comparison. Integer operands are stored little-endian in the first 8 bytes of the operands.</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct CmpLogEntry
{
    public const int MaxOperandLength = 128;

    public int Site;
    public CmpKind Kind;

    /// <summary>Size of integer operands in bytes (1, 2, 4 or 8), or 0 for byte operands.</summary>
    public byte IntegerSize;

    /// <summary>1 when the comparison was true.</summary>
    public byte Result;

    /// <summary>Flags, see <see cref="CmpLogFlags"/>.</summary>
    public CmpLogFlags Flags;

    public byte Length1;
    public byte Length2;
    public short Reserved;

    public fixed byte Operand1[MaxOperandLength];
    public fixed byte Operand2[MaxOperandLength];

    public readonly long Integer1
    {
        get
        {
            fixed (byte* ptr = Operand1)
                return *(long*)ptr;
        }
    }

    public readonly long Integer2
    {
        get
        {
            fixed (byte* ptr = Operand2)
                return *(long*)ptr;
        }
    }

    public readonly byte[] GetOperand1()
    {
        fixed (byte* ptr = Operand1)
            return new ReadOnlySpan<byte>(ptr, Math.Min((int)Length1, MaxOperandLength)).ToArray();
    }

    public readonly byte[] GetOperand2()
    {
        fixed (byte* ptr = Operand2)
            return new ReadOnlySpan<byte>(ptr, Math.Min((int)Length2, MaxOperandLength)).ToArray();
    }
}

[Flags]
public enum CmpLogFlags : byte
{
    None = 0,

    /// <summary>Operand 1 was longer than <see cref="CmpLogEntry.MaxOperandLength"/> and was truncated.</summary>
    Operand1Truncated = 1,

    /// <summary>Operand 2 was longer than <see cref="CmpLogEntry.MaxOperandLength"/> and was truncated.</summary>
    Operand2Truncated = 2,

    /// <summary>The operands were strings (encoded as UTF-8).</summary>
    String = 4,

    /// <summary>The comparison ignored case.</summary>
    IgnoreCase = 8,

    /// <summary>
    /// Operand 2 is a value for the dictionary only (a literal of a regular expression): input-to-state doesn't use the
    /// entry, operand 1 is empty.
    /// </summary>
    DictionaryOnly = 16,
}
