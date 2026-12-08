using System.Text.RegularExpressions;
using Meziantou.FuzzTesting.Runtime;

namespace Meziantou.FuzzTesting.Tests;

public sealed class RegexGeneratorTests
{
    [Theory]
    [InlineData(@"abc")]
    [InlineData(@"^ORD-[0-9]{4}-[A-F]{2}$")]
    [InlineData(@"^v(?<major>\d+)\.(?<minor>\d+)(-(alpha|beta|rc)\d*)?$")]
    [InlineData(@"^[^@\s]+@[^@\s]+\.[a-z]{2,}$")]
    [InlineData(@"\bcat\b")]
    [InlineData(@"(a|bc)+d?")]
    [InlineData(@"(?<word>\w+) \k<word>")]
    [InlineData(@"(\d)-\1")]
    [InlineData(@"[a-z-[aeiou]]{3}")]
    [InlineData(@"\p{Lu}\p{Ll}+")]
    [InlineData(@"\x41B\t\.\[")]
    [InlineData(@"(?i)hello")]
    [InlineData(@"(?:ab){2,3}c{,}")]
    [InlineData(@"a.c")]
    [InlineData(@"[\d\s_]+\W")]
    [InlineData(@"\A\d{3}(?=x)x\z")]
    [InlineData(@"#{1,2}\s+[^\n]+")]
    public void Generate_Matches(string pattern)
    {
        var regex = new Regex(pattern);
        var random = new Random(42);
        foreach (var minimal in new[] { true, false, false, false, false })
        {
            var value = RegexGenerator.Generate(pattern, RegexOptions.None, minimal, random);
            Assert.NotNull(value);
            Assert.True(regex.IsMatch(value), $"'{value}' doesn't match {pattern}");
        }
    }

    [Fact]
    public void Generate_IgnorePatternWhitespace()
    {
        const string Pattern = """
            ^ \d{2}   # day
            / \d{2}   # month
            $
            """;
        var value = RegexGenerator.Generate(Pattern, RegexOptions.IgnorePatternWhitespace, minimal: true, new Random(1));
        Assert.NotNull(value);
        Assert.Matches(new Regex(Pattern, RegexOptions.IgnorePatternWhitespace), value);
    }

    [Theory]
    [InlineData(@"(?<open>\()(?<-open>\))")]
    [InlineData(@"(?(a)a|b)")]
    [InlineData(@"(abc")]
    [InlineData(@"a{1000}")]
    public void Generate_UnsupportedPattern_ReturnsNull(string pattern)
    {
        Assert.Null(RegexGenerator.Generate(pattern, RegexOptions.None, minimal: true, new Random(1)));
    }

    [Theory]
    [InlineData(@"abc|def", new[] { "abc", "def" })]
    [InlineData(@"^ORD-[0-9]{4}-[A-F]{2}$", new[] { "ORD-" })]
    [InlineData(@"^(GET|POST|PUT) /api(/v[0-9])?\b", new[] { "GET", "POST", "PUT", " /api", "/v" })]
    [InlineData(@"(?:foo)+bar(?<name>baz)qux", new[] { "foo", "barbazqux" })]
    [InlineData(@"\x41\u0042C\.D", new[] { "ABC.D" })]
    [InlineData(@"a[bc]d", new string[0])]
    [InlineData(@"(?<open>\()(?<-open>\))", new string[0])]
    public void GetLiterals(string pattern, string[] expected)
    {
        Assert.Equal(expected, RegexGenerator.GetLiterals(pattern, RegexOptions.None));
    }

    [Theory]
    [InlineData("hello", "ORD-1234-AB", "hello", "ORD-1234-AB")]
    [InlineData("user=bob;", "user=bob;x+y", "bob;", "bob;x+y")]
    [InlineData("", "abc", "", "abc")]
    [InlineData("a long prefix 123 a long suffix", "a long prefix 456 a long suffix", " 123", " 456")]
    public void TryGetEdit_KeepsContext(string input, string candidate, string expectedFrom, string expectedTo)
    {
        Assert.True(CmpLog.TryGetEdit(input, candidate, out var from, out var to));
        Assert.Equal(expectedFrom, from);
        Assert.Equal(expectedTo, to);
        Assert.Equal(candidate, ReplaceFirst(input, from, to));
    }

    [Fact]
    public void TryGetEdit_TooLong_ReturnsFalse()
    {
        Assert.False(CmpLog.TryGetEdit("short", new string('x', CmpLogEntry.MaxOperandLength + 1), out _, out _));
    }

    private static string ReplaceFirst(string value, string from, string to)
    {
        if (from.Length == 0)
            return value + to;

        var index = value.IndexOf(from, StringComparison.Ordinal);
        return value[..index] + to + value[(index + from.Length)..];
    }
}
