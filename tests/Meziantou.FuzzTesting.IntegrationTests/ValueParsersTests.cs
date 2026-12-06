using Meziantou.FuzzTesting.Cli;

namespace Meziantou.FuzzTesting.IntegrationTests;

public sealed class ValueParsersTests
{
    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("10", 10_000)]
    [InlineData("10s", 10_000)]
    [InlineData("1.5s", 1_500)]
    [InlineData("2m", 120_000)]
    [InlineData("1h", 3_600_000)]
    [InlineData("1d", 86_400_000)]
    [InlineData("00:00:05", 5_000)]
    public void Duration(string value, long expectedMilliseconds)
    {
        Assert.True(ValueParsers.TryParseDuration(value, out var result));
        Assert.Equal(expectedMilliseconds, (long)result.TotalMilliseconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1s")]
    [InlineData("10x")]
    public void Duration_Invalid(string value) => Assert.False(ValueParsers.TryParseDuration(value, out _));

    [Theory]
    [InlineData("512", 512)]
    [InlineData("512MB", 512)]
    [InlineData("512mb", 512)]
    [InlineData("2GB", 2048)]
    [InlineData("1.5G", 1536)]
    [InlineData("2048KB", 2)]
    [InlineData("1KB", 1)]
    public void SizeMB(string value, int expected)
    {
        Assert.True(ValueParsers.TryParseSizeMB(value, out var result));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("256", 256)]
    [InlineData("256KB", 256)]
    [InlineData("1MB", 1024)]
    public void SizeKB(string value, int expected)
    {
        Assert.True(ValueParsers.TryParseSizeKB(value, out var result));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GB")]
    [InlineData("12XB")]
    [InlineData("99999999999GB")]
    public void Size_Invalid(string value) => Assert.False(ValueParsers.TryParseSizeMB(value, out _));
}
