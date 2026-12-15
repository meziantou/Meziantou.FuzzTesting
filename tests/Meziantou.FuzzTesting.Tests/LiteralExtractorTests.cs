using System.Text;
using Meziantou.FuzzTesting.Engine.Mutations;
using Samples.Targets;

namespace Meziantou.FuzzTesting.Tests;

public sealed class LiteralExtractorTests
{
    [Fact]
    public void Extract_StringAndUtf8Literals()
    {
        var literals = LiteralExtractor.Extract(typeof(FuzzingTargets).Assembly.Location).Select(Encoding.UTF8.GetString).ToList();

        // ldstr
        Assert.Contains("admin", literals);
        Assert.Contains("cmd:", literals);
        Assert.Contains("SEED:7f3a91", literals);

        // "..."u8: static data, without the NUL that follows it
        Assert.Contains("abc", literals);
        Assert.Contains("name", literals);

        // Messages are not tokens
        Assert.DoesNotContain("Found the admin command", literals);
        Assert.All(literals, literal => Assert.InRange(Encoding.UTF8.GetByteCount(literal), 1, LiteralExtractor.MaxLiteralLength));
    }


    [Fact]
    public void Extract_UnpairedSurrogate_IsEncodedLosslessly()
    {
        // TypedTargets has the token "\uD800": UTF-8 would give U+FFFD
        var literals = LiteralExtractor.Extract(typeof(TypedTargets).Assembly.Location);
        Assert.Contains(literals, literal => literal.AsSpan().SequenceEqual(new byte[] { 0xED, 0xA0, 0x80 }));
    }
    [Theory]
    [InlineData("admin", true)]
    [InlineData("=", true)]
    [InlineData("\r\n", true)]
    [InlineData("Content-Type: ", true)]
    [InlineData("", false)]
    [InlineData("\0x", false)]
    [InlineData("The value is invalid", false)]
    [InlineData("0123456789abcdef0123456789abcdef0", false)]
    public void IsToken(string value, bool expected) => Assert.Equal(expected, LiteralExtractor.IsToken(value));
}
