using System.Text;

namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzInputTests
{
    private enum Color { Red = 1, Green = 5, Blue = 10 }

    private enum Empty { }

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
            case 21: Assert.True(Enum.IsDefined(input.ReadEnum<Color>())); break;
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
