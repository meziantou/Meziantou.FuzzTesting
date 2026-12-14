using System.Buffers;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Tests;

public sealed class LosslessUtf8EncodingTests
{
    private static readonly LosslessUtf8Encoding Lossless = LosslessUtf8Encoding.Instance;

    // Characters, not strings: xUnit and the reports replace the unpaired surrogates
    public static TheoryData<byte[], int[]> Values => new()
    {
        { [], [] },
        { [0x61, 0xC3, 0xA9, 0xE2, 0x82, 0xAC, 0xF0, 0x9F, 0x98, 0x80], [0x61, 0xE9, 0x20AC, 0xD83D, 0xDE00] },
        { [0xEF, 0xBB, 0xBF, 0x61], [0xFEFF, 0x61] }, // The BOM is kept
        { [0xEF, 0xBF, 0xBD], [0xFFFD] }, // A real U+FFFD
        { [0xED, 0x9F, 0xBF], [0xD7FF] }, // The last character before the surrogates
        { [0xED, 0xA0, 0x80], [0xD800] },
        { [0xED, 0xAF, 0xBF], [0xDBFF] },
        { [0xED, 0xB0, 0x80], [0xDC00] },
        { [0xED, 0xBF, 0xBF], [0xDFFF] },
        { [0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80], [0xD83D, 0xDE00] }, // CESU-8: a pair
        { [0xED, 0xA0], [0xDCED, 0xDCA0] }, // Truncated
        { [0xED, 0xA0, 0x7F], [0xDCED, 0xDCA0, 0x7F] },
        { [0x80], [0xDC80] },
        { [0xFF, 0x61], [0xDCFF, 0x61] },
        { [0xC0, 0x80], [0xDCC0, 0xDC80] }, // Overlong
        { [0xE2, 0x82], [0xDCE2, 0xDC82] },
        { [0xF0, 0x9F, 0x98], [0xDCF0, 0xDC9F, 0xDC98] },
        { [0xF4, 0x90, 0x80, 0x80], [0xDCF4, 0xDC90, 0xDC80, 0xDC80] }, // Above U+10FFFF
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Decode(byte[] bytes, int[] expected)
    {
        Assert.Equal(expected, Lossless.GetString(bytes).Select(c => (int)c));
        Assert.Equal(expected, new FuzzInput(bytes).ReadRemainingString(Lossless).Select(c => (int)c));
        Assert.Equal(expected, new FuzzInput(bytes).ReadString(encoding: Lossless).Select(c => (int)c));

        // The members of the base class
        Encoding encoding = Lossless;
        Assert.Equal(expected, encoding.GetString((ReadOnlySpan<byte>)bytes).Select(c => (int)c));
        Assert.Equal(expected, encoding.GetString(bytes, 0, bytes.Length).Select(c => (int)c));
        Assert.Equal(expected, encoding.GetChars(bytes).Select(c => (int)c));
        Assert.Equal(expected.Length, encoding.GetCharCount(bytes));
    }

    [Fact]
    public void Decode_RandomInputs_MatchesTheReference()
    {
        var random = new Random(1);
        byte[] interesting = [0x00, (byte)'a', 0x7F, 0x80, 0x9F, 0xA0, 0xBF, 0xC2, 0xE0, 0xE2, 0xED, 0xEF, 0xF0, 0xF4, 0xFF];
        for (var i = 0; i < 50_000; i++)
        {
            var bytes = new byte[random.Next(0, 12)];
            foreach (ref var b in bytes.AsSpan())
            {
                b = random.Next(3) == 0 ? (byte)random.Next(256) : interesting[random.Next(interesting.Length)];
            }

            var text = Lossless.GetString(bytes);
            Assert.True(string.Equals(DecodeReference(bytes), text, StringComparison.Ordinal), Convert.ToHexString(bytes));

            // Encoding the text gives an input that decodes to it
            Assert.True(string.Equals(text, Lossless.GetString(Lossless.GetBytes(text)), StringComparison.Ordinal), Convert.ToHexString(bytes));
            if (System.Text.Unicode.Utf8.IsValid(bytes))
            {
                Assert.Equal(bytes, Lossless.GetBytes(text));
            }
        }
    }

    // FuzzText.Decode of Meziantou.Framework: the existing corpora depend on it
    private static string DecodeReference(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder(data.Length);
        Span<char> pair = stackalloc char[2];
        while (!data.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(data, out var rune, out var consumed) is OperationStatus.Done)
            {
                builder.Append(pair[..rune.EncodeToUtf16(pair)]);
                data = data[consumed..];
            }
            else if (data.Length >= 3 && data[0] is 0xED && data[1] is >= 0xA0 and <= 0xBF && data[2] is >= 0x80 and <= 0xBF)
            {
                builder.Append((char)(0xD000 | ((data[1] & 0x3F) << 6) | (data[2] & 0x3F)));
                data = data[3..];
            }
            else
            {
                builder.Append((char)(0xDC00 | data[0]));
                data = data[1..];
            }
        }

        return builder.ToString();
    }

    [Fact]
    public void Encode()
    {
        Assert.Equal([0x61, 0xED, 0xA0, 0x80, 0xC3, 0xA9, 0xED, 0xB3, 0xBF], Lossless.GetBytes("a\uD800é\uDCFF"));
        Assert.Equal("a😀é€"u8.ToArray(), Lossless.GetBytes("a😀é€"));
        Assert.Throws<ArgumentException>(() => Lossless.GetBytes("abc", new byte[2]));
        Assert.Throws<ArgumentException>(() => Lossless.GetChars([0xFF, 0xFF], new char[1]));
    }

    [Fact]
    public void Streams_AreNotSupported()
    {
        Assert.Throws<NotSupportedException>(() => Lossless.GetDecoder());
        Assert.Throws<NotSupportedException>(() => Lossless.GetEncoder());
    }

    [Fact]
    public void ReadString_ReadsTheSameBytesAsTheDefaultDecoding()
    {
        var random = new Random(2);
        for (var i = 0; i < 5_000; i++)
        {
            var bytes = new byte[random.Next(0, 60)];
            random.NextBytes(bytes);
            for (var j = 0; j < bytes.Length; j += 7)
            {
                bytes[j] = (byte)'\\';
            }

            var maxLength = random.Next(0, 8);
            var input = new FuzzInput(bytes, trackReads: true);
            var lossless = new FuzzInput(bytes, trackReads: true);
            input.ReadString(maxLength);
            Assert.True(lossless.ReadString(maxLength, Lossless).Length <= maxLength);
            Assert.Equal(input.Position, lossless.Position);

            var read = Assert.Single(lossless.Reads.ToArray());
            Assert.Equal(FuzzInputReadKind.String, read.Kind);
            Assert.True(read.IsLosslessString);
            Assert.False(input.Reads[0].IsLosslessString);
        }
    }

    [Fact]
    public void ReadString_KeepsAnUnpairedSurrogateAtTheEnd()
    {
        Assert.Equal(['a', '\uD800'], new FuzzInput([0x61, 0xED, 0xA0, 0x80, 0x62]).ReadString(maxLength: 2, Lossless).ToCharArray());
        Assert.Equal("a", new FuzzInput("a😀b"u8.ToArray()).ReadString(maxLength: 2, Lossless));
    }

    [ThreadStatic]
    private static string[]? s_values;

    [FuzzTarget]
    private static void LosslessParameters(string a, [LosslessStrings] string b, [LosslessStrings] string c) => s_values = [a, b, c];

    [FuzzTarget]
    private static void LosslessCollection(string a, [LosslessStrings] string[] values) => s_values = [a, .. values];

    private static void Run(string method, byte[] data)
        => FuzzTargetInvoker.Create(FuzzTargetDiscovery.Find(typeof(LosslessUtf8EncodingTests).Assembly, method)).InvokeAndWait(new FuzzInput(data));

    private static void AssertValues(params int[][] expected) => Assert.Equal(expected, s_values!.Select(value => value.Select(c => (int)c).ToArray()));

    [Fact]
    public void Attribute_OnAParameter_OfAPrivateTarget()
    {
        byte[] data = [0xFF, (byte)'\\', 0, 0xFE, (byte)'\\', 0, 0xFD];
        Run(nameof(LosslessParameters), data);
        AssertValues([0xFFFD], [0xDCFE], [0xDCFD]);

        Run(nameof(LosslessCollection), data);
        AssertValues([0xFFFD], [0xDCFE], [0xDCFD]);
    }

    [Fact]
    public void Attribute_OnTheAssemblyOfTheMethod()
    {
        // static string Target(string a, [LosslessStrings(false)] string b) => a + b, in an assembly with [LosslessStrings]
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("LosslessStrings"), AssemblyBuilderAccess.Run);
        assembly.SetCustomAttribute(new CustomAttributeBuilder(typeof(LosslessStringsAttribute).GetConstructor([])!, []));
        var type = assembly.DefineDynamicModule("LosslessStrings").DefineType("Targets", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var builder = type.DefineMethod("Target", MethodAttributes.Public | MethodAttributes.Static, typeof(string), [typeof(string), typeof(string)]);
        builder.DefineParameter(2, ParameterAttributes.None, "b").SetCustomAttribute(new CustomAttributeBuilder(typeof(LosslessStringsAttribute).GetConstructor([typeof(bool)])!, [false]));
        builder.SetCustomAttribute(new CustomAttributeBuilder(typeof(FuzzTargetAttribute).GetConstructor([])!, []));
        var il = builder.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!);
        il.Emit(OpCodes.Ret);

        var invoker = FuzzTargetInvoker.Create(FuzzTargetDescriptor.FromMethod(type.CreateType().GetMethod("Target")!));
        Assert.Equal([0xDCFF, 0xFFFD], ((string)invoker.Invoke(new FuzzInput([0xFF, (byte)'\\', 0, 0xFE]))!).Select(c => (int)c));
    }
}
