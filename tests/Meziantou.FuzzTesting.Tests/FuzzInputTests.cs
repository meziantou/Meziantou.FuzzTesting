using System.Text;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzInputTests
{
    private enum Color { Red = 1, Green = 5, Blue = 10 }

    private enum Empty { }

    [Flags]
    private enum Options { None = 0, A = 1, B = 2, C = 8 }

    [Flags]
    private enum FlagsWithCombination : byte { Read = 1, Write = 2, ReadWrite = 3, Execute = 16 }

    [Flags]
    private enum EmptyFlags { }

    [Flags]
    private enum OnlyZeroFlags { None = 0 }

    [Flags]
    private enum NegativeFlags : sbyte { A = 1, Sign = -128 }

    [Flags]
    private enum LargeFlags : ulong { Low = 1, High = 1UL << 63 }

    [Flags]
    private enum ManyFlags : ulong
    {
        F0 = 1UL << 0, F1 = 1UL << 1, F2 = 1UL << 2, F3 = 1UL << 3, F4 = 1UL << 4, F5 = 1UL << 5, F6 = 1UL << 6, F7 = 1UL << 7,
        F8 = 1UL << 8, F9 = 1UL << 9, F10 = 1UL << 10, F11 = 1UL << 11, F12 = 1UL << 12, F13 = 1UL << 13, F14 = 1UL << 14, F15 = 1UL << 15,
        F16 = 1UL << 16, F17 = 1UL << 17, F18 = 1UL << 18, F19 = 1UL << 19, F20 = 1UL << 20, F21 = 1UL << 21, F22 = 1UL << 22, F23 = 1UL << 23,
        F24 = 1UL << 24, F25 = 1UL << 25, F26 = 1UL << 26, F27 = 1UL << 27, F28 = 1UL << 28, F29 = 1UL << 29, F30 = 1UL << 30, F31 = 1UL << 31,
        F32 = 1UL << 32, F33 = 1UL << 33, F34 = 1UL << 34, F35 = 1UL << 35, F36 = 1UL << 36, F37 = 1UL << 37, F38 = 1UL << 38, F39 = 1UL << 39,
        F40 = 1UL << 40, F41 = 1UL << 41, F42 = 1UL << 42, F43 = 1UL << 43, F44 = 1UL << 44, F45 = 1UL << 45, F46 = 1UL << 46, F47 = 1UL << 47,
        F48 = 1UL << 48, F49 = 1UL << 49, F50 = 1UL << 50, F51 = 1UL << 51, F52 = 1UL << 52, F53 = 1UL << 53, F54 = 1UL << 54, F55 = 1UL << 55,
        F56 = 1UL << 56, F57 = 1UL << 57, F58 = 1UL << 58, F59 = 1UL << 59, F60 = 1UL << 60, F61 = 1UL << 61, F62 = 1UL << 62, F63 = 1UL << 63,
        Low = F0 | F1,
    }

    [Fact]
    public void EmptyInput_ReturnsDefaults()
    {
        var input = new FuzzInput([]);
        Assert.True(input.IsEmpty);
        Assert.False(input.ReadBoolean());
        Assert.Equal(0, input.ReadInt32());
        Assert.Equal(0L, input.ReadInt64());
        Assert.Equal(0d, input.ReadDouble());
        Assert.Equal(0m, input.ReadDecimal());
        Assert.Equal(Guid.Empty, input.ReadGuid());
        Assert.Equal("", input.ReadString());
        Assert.Empty(input.ReadBytes(10));
        Assert.Empty(input.ReadRemainingBytes());
        Assert.Equal("", input.ReadRemainingString());
        Assert.Equal(5, input.ReadInt32InRange(5, 10));
        Assert.Equal(Color.Red, input.ReadEnum<Color>());
        Assert.Equal("a", input.PickOne(["a", "b"]));
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public void Integers_AreLittleEndian()
    {
        var input = new FuzzInput([0x01, 0x02, 0x03, 0x04, 0xFF, 0xFE]);
        Assert.Equal(0x04030201, input.ReadInt32());
        Assert.Equal(unchecked((short)0xFEFF), input.ReadInt16());
        Assert.True(input.IsEmpty);
    }

    [Fact]
    public void PartialRead_PadsWithZeros()
    {
        var input = new FuzzInput([0x01, 0x02], trackReads: true);
        Assert.Equal(0x0201, input.ReadInt32());
        Assert.Equal(2, input.Position);
        var read = Assert.Single(input.Reads.ToArray());
        Assert.Equal(new FuzzInputRead(0, 2, FuzzInputReadKind.Int32), read);
    }

    [Fact]
    public void Reads_AreTracked()
    {
        var input = new FuzzInput([1, 0, 0, 0, 2, (byte)'a', (byte)'b', (byte)'\\', (byte)'x', 9, 9, 9], trackReads: true);
        input.ReadInt32();
        input.ReadBoolean();
        input.ReadString();
        input.ReadInt32InRange(0, 300);
        input.ReadRemainingBytes();

        Assert.Equal(
            [
                new FuzzInputRead(0, 4, FuzzInputReadKind.Int32),
                new FuzzInputRead(4, 1, FuzzInputReadKind.Boolean),
                new FuzzInputRead(5, 4, FuzzInputReadKind.String),
                new FuzzInputRead(9, 2, FuzzInputReadKind.IntegerInRange, 0, 300),
                new FuzzInputRead(11, 1, FuzzInputReadKind.RemainingBytes),
            ],
            input.Reads.ToArray());
    }

    [Fact]
    public void Reads_NotTrackedByDefault()
    {
        var input = new FuzzInput([1, 2, 3, 4]);
        input.ReadInt32();
        Assert.True(input.Reads.IsEmpty);
        Assert.False(input.IsTrackingReads);
    }

    [Fact]
    public void ClearReads()
    {
        var input = new FuzzInput([1, 2, 3, 4], trackReads: true);
        input.ReadInt32();
        input.ClearReads();
        Assert.True(input.Reads.IsEmpty);
    }

    [Theory]
    [InlineData(new byte[] { (byte)'a', (byte)'b', (byte)'c' }, "abc", 3)]
    [InlineData(new byte[] { (byte)'a', (byte)'\\', (byte)'\\', (byte)'b' }, "a\\b", 4)]
    [InlineData(new byte[] { (byte)'a', (byte)'\\', (byte)'x', (byte)'b' }, "a", 3)]
    [InlineData(new byte[] { (byte)'a', (byte)'\\' }, "a\\", 2)]
    public void ReadString_VariableLengthEncoding(byte[] data, string expected, int consumed)
    {
        var input = new FuzzInput(data);
        Assert.Equal(expected, input.ReadString());
        Assert.Equal(consumed, input.Position);
    }

    [Fact]
    public void ReadString_RespectsMaxLength()
    {
        var input = new FuzzInput(Encoding.UTF8.GetBytes(new string('a', 100)));
        Assert.Equal(new string('a', 10), input.ReadString(maxLength: 10));
    }

    [Fact]
    public void ReadString_DoesNotSplitSurrogatePairs()
    {
        var input = new FuzzInput(Encoding.UTF8.GetBytes("a😀b"));
        var value = input.ReadString(maxLength: 2);
        Assert.Equal("a", value);
    }

    [Fact]
    public void ReadString_WithEncoding()
    {
        var input = new FuzzInput(Encoding.Unicode.GetBytes("hé"));
        Assert.Equal("hé", input.ReadString(encoding: Encoding.Unicode));
    }

    [Fact]
    public void ReadString_InvalidUtf8_DoesNotThrow()
    {
        var input = new FuzzInput([0xC3, 0x28, 0xFF]);
        Assert.Equal("�(�", input.ReadString());
    }

    [Fact]
    public void ReadVariableLengthBytes()
    {
        var input = new FuzzInput([1, 2, (byte)'\\', 0, 3]);
        Assert.Equal([1, 2], input.ReadVariableLengthBytes());
        Assert.Equal([3], input.ReadRemainingBytes());
    }

    [Fact]
    public void ReadBytes_Exact()
    {
        var input = new FuzzInput([1, 2, 3, 4, 5]);
        Assert.Equal([1, 2], input.ReadBytes(2));
        Assert.Equal([3, 4, 5], input.ReadBytes(10));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 255, 1)]
    [InlineData(0, 256, 2)]
    [InlineData(-10, 10, 1)]
    [InlineData(int.MinValue, int.MaxValue, 4)]
    public void ReadInt32InRange_UsesMinimalBytes(int min, int max, int expectedBytes)
    {
        var input = new FuzzInput(new byte[16]);
        input.ReadInt32InRange(min, max);
        Assert.Equal(expectedBytes, input.Position);
    }

    [Fact]
    public void ReadInt64InRange_FullRange()
    {
        var input = new FuzzInput([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        Assert.Equal(long.MaxValue, input.ReadInt64InRange(long.MinValue, long.MaxValue));
    }

    [Fact]
    public void ReadInt32InRange_InvalidRange_Throws()
    {
        var input = new FuzzInput([1]);
        Assert.Throws<ArgumentException>(() => input.ReadInt32InRange(10, 0));
    }

    [Fact]
    public void ReadEnum_ReturnsDefinedValue()
    {
        var input = new FuzzInput([0, 1, 2, 3]);
        Assert.Equal(Color.Red, input.ReadEnum<Color>());
        Assert.Equal(Color.Green, input.ReadEnum<Color>());
        Assert.Equal(Color.Blue, input.ReadEnum<Color>());
        Assert.Equal(Color.Red, input.ReadEnum<Color>());
    }

    [Fact]
    public void ReadEnum_Flags_ReturnsCombinationOfDefinedValues()
    {
        // Bit i of the mask selects the i-th non-zero value: A, B, C
        var input = new FuzzInput([0b000, 0b001, 0b010, 0b100, 0b011, 0b111, 0b1111_1101], trackReads: true);
        Assert.Equal(Options.None, input.ReadEnum<Options>());
        Assert.Equal(Options.A, input.ReadEnum<Options>());
        Assert.Equal(Options.B, input.ReadEnum<Options>());
        Assert.Equal(Options.C, input.ReadEnum<Options>());
        Assert.Equal(Options.A | Options.B, input.ReadEnum<Options>());
        Assert.Equal(Options.A | Options.B | Options.C, input.ReadEnum<Options>());
        Assert.Equal(Options.A | Options.C, input.ReadEnum<Options>()); // Bits beyond the number of values are ignored
        Assert.True(input.IsEmpty);
        Assert.Equal(new FuzzInputRead(0, 1, FuzzInputReadKind.FlagsEnum, 0, 7), input.Reads[0]);
    }

    [Fact]
    public void ReadEnum_Flags_EveryCombinationIsReachable()
    {
        var values = Enumerable.Range(0, 256).Select(i => new FuzzInput([(byte)i]).ReadEnum<Options>()).ToHashSet();
        Assert.Equal(8, values.Count);
        Assert.All(values, value => Assert.Equal(0, (int)value & ~(int)(Options.A | Options.B | Options.C)));
    }

    [Fact]
    public void ReadEnum_Flags_SingleBitValuesComeFirst()
    {
        // Values: Read, Write, Execute, then ReadWrite
        Assert.Equal(FlagsWithCombination.Execute, new FuzzInput([0b0100]).ReadEnum<FlagsWithCombination>());
        Assert.Equal(FlagsWithCombination.ReadWrite, new FuzzInput([0b1000]).ReadEnum<FlagsWithCombination>());
        Assert.Equal(FlagsWithCombination.ReadWrite | FlagsWithCombination.Execute, new FuzzInput([0b1101]).ReadEnum<FlagsWithCombination>());
    }

    [Fact]
    public void ReadEnum_Flags_NoNonZeroValue_ReturnsDefaultWithoutReading()
    {
        var input = new FuzzInput([0xFF, 0xFF]);
        Assert.Equal(default, input.ReadEnum<EmptyFlags>());
        Assert.Equal(OnlyZeroFlags.None, input.ReadEnum<OnlyZeroFlags>());
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public void ReadEnum_Flags_SignedAndWideUnderlyingTypes()
    {
        Assert.Equal(NegativeFlags.A | NegativeFlags.Sign, new FuzzInput([0b11]).ReadEnum<NegativeFlags>());
        Assert.Equal(LargeFlags.Low | LargeFlags.High, new FuzzInput([0b11]).ReadEnum<LargeFlags>());
    }

    [Fact]
    public void ReadEnum_Flags_MoreThan64Values_KeepsSingleBitValues()
    {
        // 65 non-zero values: the 64 single-bit values are kept, so every bit is reachable with 8 bytes
        var input = new FuzzInput(Enumerable.Repeat((byte)0xFF, 9).ToArray(), trackReads: true);
        Assert.Equal((ManyFlags)ulong.MaxValue, input.ReadEnum<ManyFlags>());
        Assert.Equal(new FuzzInputRead(0, 8, FuzzInputReadKind.FlagsEnum, 0, -1), input.Reads[0]);
    }

    [Fact]
    public void ReadEnum_EmptyEnum_ReturnsDefault()
    {
        var input = new FuzzInput([1]);
        Assert.Equal(default, input.ReadEnum<Empty>());
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public void PickOne_EmptyList_Throws()
    {
        var input = new FuzzInput([1]);
        Assert.Throws<ArgumentException>(() => input.PickOne(Array.Empty<int>()));
    }

    [Fact]
    public void ReadDecimal_ScaleIsClamped()
    {
        var input = new FuzzInput([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF]);
        var value = input.ReadDecimal();
        Assert.True(value < 0);
        Assert.Equal(13, input.Position);
    }

    [Fact]
    public void ReadDateTimeOffset_AlwaysValid()
    {
        var input = new FuzzInput(Enumerable.Repeat((byte)0xFF, 10).ToArray());
        var value = input.ReadDateTimeOffset();
        Assert.InRange(value.UtcDateTime, DateTime.MinValue, DateTime.MaxValue);
    }

    [Fact]
    public void ReadLength()
    {
        var input = new FuzzInput([200]);
        Assert.InRange(input.ReadLength(10), 0, 10);
    }

    [Fact]
    public void RandomInputs_NeverThrow()
    {
        var random = new Random(42);
        for (var iteration = 0; iteration < 5000; iteration++)
        {
            var data = new byte[random.Next(0, 64)];
            random.NextBytes(data);
            var input = new FuzzInput(data, trackReads: true);
            var operations = random.Next(1, 20);
            for (var i = 0; i < operations; i++)
            {
                ReadRandom(input, random);
            }

            Assert.InRange(input.Position, 0, data.Length);
            var lastEnd = 0;
            foreach (var read in input.Reads)
            {
                Assert.Equal(lastEnd, read.Offset);
                Assert.True(read.Length >= 0);
                lastEnd = read.Offset + read.Length;
            }

            Assert.Equal(input.Position, lastEnd);
        }
    }

    private static void ReadRandom(FuzzInput input, Random random)
    {
        switch (random.Next(0, 32))
        {
            case 0: input.ReadBoolean(); break;
            case 1: input.ReadByte(); break;
            case 2: input.ReadSByte(); break;
            case 3: input.ReadInt16(); break;
            case 4: input.ReadUInt16(); break;
            case 5: input.ReadInt32(); break;
            case 6: input.ReadUInt32(); break;
            case 7: input.ReadInt64(); break;
            case 8: input.ReadUInt64(); break;
            case 9: input.ReadInt128(); break;
            case 10: input.ReadUInt128(); break;
            case 11: input.ReadChar(); break;
            case 12: input.ReadHalf(); break;
            case 13: input.ReadSingle(); break;
            case 14: input.ReadDouble(); break;
            case 15: input.ReadDecimal(); break;
            case 16: input.ReadGuid(); break;
            case 17: input.ReadDateTime(); break;
            case 18: input.ReadDateTimeOffset(); break;
            case 19: input.ReadTimeSpan(); break;
            case 20:
                var min = random.Next(int.MinValue, int.MaxValue);
                var max = random.Next(min, int.MaxValue);
                Assert.InRange(input.ReadInt32InRange(min, max), min, max);
                break;
            case 21: Assert.True(Enum.IsDefined(input.ReadEnum<Color>())); Assert.Equal(0, (int)input.ReadEnum<Options>() & ~0b1011); break;
            case 22: Assert.Contains(input.PickOne([1, 2, 3]), new[] { 1, 2, 3 }); break;
            case 23: Assert.InRange(input.ReadLength(100), 0, 100); break;
            case 24: Assert.True(input.ReadBytes(random.Next(0, 10)).Length <= 10); break;
            case 25: Assert.True(input.ReadVariableLengthBytes(5).Length <= 5); break;
            case 26: Assert.True(input.ReadString(maxLength: 5).Length <= 5); break;
            case 27: input.ReadString(encoding: Encoding.Unicode); break;
            case 28: input.ReadRemainingBytes(); break;
            case 29: input.ReadRemainingString(); break;
            case 30:
                var value = input.ReadInt64InRange(long.MinValue, long.MaxValue);
                Assert.InRange(value, long.MinValue, long.MaxValue);
                break;
            default: input.ReadBytesAsSpan(3); break;
        }
    }
}
