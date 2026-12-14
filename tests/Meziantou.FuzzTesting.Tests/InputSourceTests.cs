#pragma warning disable IDE0051 // Remove unused private members: found by reflection
#pragma warning disable CA1823 // Avoid unused private fields: found by reflection
using System.Reflection;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;

namespace Meziantou.FuzzTesting.Tests;

/// <summary>The seeds and the dictionaries computed by code: [FuzzSeedSource] and [FuzzDictionary].</summary>
public sealed class InputSourceTests
{
    private static FuzzTargetDescriptor GetTarget(string method, Type? type = null)
        => FuzzTargetDescriptor.FromMethod((type ?? typeof(InputSourceTargets)).GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!);

    [Theory]
    [InlineData("PrivateMethod", "GetBytes[0] a|GetBytes[1] FF")]
    [InlineData("PrivateProperty", "Texts[0] a,b|Texts[1] \\r\\n|Texts[2] EDA080")]
    [InlineData("PrivateField", "s_memories[0] a|s_memories[1]")]
    [InlineData("PublicArray", "Array[0] a")]
    [InlineData("OtherType", "Shared[0] shared")]
    [InlineData("Overloaded", "GetOverloaded[0] no parameter")]
    [InlineData("NamedBytes", "GetNamedBytes[0] first|GetNamedBytes[1] two\\nlines|GetNamedBytes[2] a")]
    [InlineData("NamedMemoriesTarget", "NamedMemories[0] first")]
    [InlineData("NamedTextsTarget", "NamedTexts[0] first")]
    [InlineData("Several", "[FuzzSeed] attribute|GetBytes[0] a|GetBytes[1] FF|Shared[0] shared")]
    [InlineData("Empty", "")]
    public void Seeds_Names(string method, string expected)
        => Assert.Equal(expected, string.Join('|', GetTarget(method).Seeds.Select(seed => seed.DisplayName)));

    [Fact]
    public void Seeds_Data()
    {
        Assert.Equal([[(byte)'a'], [0xFF]], GetTarget("PrivateMethod").Seeds.Select(seed => seed.Data));
        Assert.Equal(["a,b"u8.ToArray(), "\r\n"u8.ToArray(), [0xED, 0xA0, 0x80]], GetTarget("PrivateProperty").Seeds.Select(seed => seed.Data));
        Assert.Equal([[(byte)'a'], []], GetTarget("PrivateField").Seeds.Select(seed => seed.Data));
        Assert.Equal([[1], [2], [(byte)'a']], GetTarget("NamedBytes").Seeds.Select(seed => seed.Data));
        Assert.Equal([[1]], GetTarget("NamedMemoriesTarget").Seeds.Select(seed => seed.Data));
        Assert.Equal([[0xED, 0xA0, 0x80]], GetTarget("NamedTextsTarget").Seeds.Select(seed => seed.Data));
    }

    [Fact]
    public void Dictionary_OfAllTheKindsOfMembers()
    {
        // One byte per item, unlike a string: "ÿ" is C3 BF
        Assert.Equal([[(byte)'a'], [0xFF]], GetTarget("BinaryDictionary").Dictionary);

        // Several attributes, with duplicates ("a" is in three members) and an empty token
        Assert.Equal([[(byte)'a'], [0xFF], "a,b"u8.ToArray(), "\r\n"u8.ToArray(), [0xED, 0xA0, 0x80], "shared"u8.ToArray()], GetTarget("SeveralDictionaries").Dictionary);
        Assert.Empty(GetTarget("PrivateMethod").Dictionary);
    }

    [Fact]
    public void Members_AreReadWhenTheInputsAreNeeded()
    {
        // Not when the targets are listed
        Assert.Contains(FuzzTargetDiscovery.Discover(typeof(LazyTargets)), t => t.Name == "Lazy");
        var target = GetTarget("Lazy", typeof(LazyTargets));
        var info = FuzzTargetInfo.Create(target, includeInputs: false);
        target.ValidateInputSources();
        Assert.Empty(info.Seeds);
        Assert.Empty(info.Dictionary);
        Assert.Equal(0, LazyTargets.SeedReads);
        Assert.Equal(0, LazyTargets.DictionaryReads);

        // Once per descriptor
        info = FuzzTargetInfo.Create(target);
        _ = target.Seeds;
        Assert.Equal([[1]], info.Seeds);
        Assert.Equal(["GetSeeds[0] lazy"], info.SeedNames);
        Assert.Equal([[2]], info.Dictionary);
        Assert.Equal(1, LazyTargets.SeedReads);
        Assert.Equal(1, LazyTargets.DictionaryReads);
    }

    [Theory]
    [InlineData("MissingSeeds", "InvalidSourceTargets.DoesNotExist' of [FuzzSeedSource]", "doesn't exist")]
    [InlineData("MissingInOtherType", "SharedSources.GetBytes' of [FuzzSeedSource]", "doesn't exist")]
    [InlineData("EmptyName", "InvalidSourceTargets.' of [FuzzSeedSource]", "doesn't exist")]
    [InlineData("NotAValueMember", "InvalidSourceTargets.Nested' of [FuzzSeedSource]", "doesn't exist")]
    [InlineData("InstanceMethod", "InvalidSourceTargets.GetInstance' of [FuzzSeedSource]", "must be static")]
    [InlineData("InstanceField", "InvalidSourceTargets._field' of [FuzzDictionary]", "must be static")]
    [InlineData("InstanceProperty", "InvalidSourceTargets.Property' of [FuzzDictionary]", "must be static")]
    [InlineData("WithParameter", "InvalidSourceTargets.GetWithParameter' of [FuzzSeedSource]", "must be a static method without parameters")]
    [InlineData("WriteOnly", "InvalidSourceTargets.WriteOnlyProperty' of [FuzzSeedSource]", "a static property with a getter")]
    [InlineData("OneInput", "InvalidSourceTargets.OneInputMember' of [FuzzSeedSource]", "has the type 'System.Byte[]', which is not supported")]
    [InlineData("OneText", "InvalidSourceTargets.OneTextMember' of [FuzzDictionary]", "has the type 'System.String', which is not supported")]
    [InlineData("WrongItem", "InvalidSourceTargets.Integers' of [FuzzSeedSource]", "which is not supported")]
    [InlineData("NamedDictionary", "InvalidSourceTargets.NamedTokens' of [FuzzDictionary]", "which is not supported")]
    [InlineData("OpenGenericType", "of [FuzzSeedSource]", "is declared by an open generic type")]
    public void InvalidMember_IsAnError_WithoutReadingIt(string method, string expectedMember, string expectedMessage)
    {
        var target = GetTarget(method, typeof(InvalidSourceTargets));
        foreach (var action in new Action[] { target.ValidateInputSources, () => FuzzTargetInfo.Create(target) })
        {
            var exception = Assert.Throws<FuzzTargetException>(action);
            Assert.Contains(expectedMember, exception.Message, StringComparison.Ordinal);
            Assert.Contains("on fuzz target 'Meziantou.FuzzTesting.Tests.InvalidSourceTargets." + method + "'", exception.Message, StringComparison.Ordinal);
            Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Throwing", "GetThrowing' of [FuzzSeedSource]", "Cannot compute the seeds")]
    [InlineData("NullCollection", "NullMember' of [FuzzSeedSource]", "is null")]
    [InlineData("NullItem", "NullItemMember' of [FuzzDictionary]", "contains null, at index 1")]
    [InlineData("NullNamedItem", "NullNamedMember' of [FuzzSeedSource]", "contains null, at index 0")]
    public void MemberWithoutInputs_IsAnError_WhenItIsRead(string method, string expectedMember, string expectedMessage)
    {
        var target = GetTarget(method, typeof(InvalidSourceTargets));
        target.ValidateInputSources();
        var exception = Assert.Throws<FuzzTargetException>(() => FuzzTargetInfo.Create(target));
        Assert.Contains(expectedMember, exception.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidSourceTargets." + method, exception.Message, StringComparison.Ordinal);
        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidMember_IsReportedByTheAgent()
    {
        var assemblyPath = typeof(InvalidSourceTargets).Assembly.Location;
        var targets = FuzzTargetLister.List(assemblyPath);
        Assert.Contains("InvalidSourceTargets.DoesNotExist' of [FuzzSeedSource]", Assert.Single(targets, t => t.Name == "MissingSeeds").Error, StringComparison.Ordinal);
        Assert.Null(Assert.Single(targets, t => t.Name == "Throwing").Error);
        Assert.Null(Assert.Single(targets, t => t.Name == "named").Error);

        var exception = Assert.Throws<FuzzTargetException>(() => AgentProcess.Start(new AgentProcessOptions { TargetAssemblyPath = assemblyPath, TargetName = "MissingSeeds" }));
        Assert.Contains("InvalidSourceTargets.DoesNotExist' of [FuzzSeedSource]", exception.Message, StringComparison.Ordinal);

        using var agent = AgentProcess.Start(new AgentProcessOptions { TargetAssemblyPath = assemblyPath, TargetName = "named" });
        Assert.Equal(["NamedMemories[0] first"], agent.TargetInfo.SeedNames);
        Assert.Equal([[1]], agent.TargetInfo.Seeds);
    }
}

public static class InputSourceTargets
{
    private static readonly ReadOnlyMemory<byte>[] s_memories = ["a"u8.ToArray(), default];

    public static readonly byte[][] Array = [[(byte)'a']];

    private static List<string> Texts => ["a,b", "\r\n", "\uD800"];

    private static IReadOnlyList<(string Name, ReadOnlyMemory<byte> Data)> NamedMemories => [("first", new byte[] { 1 })];

    private static (string Name, string Text)[] NamedTexts => [("first", "\uD800")];

    private static string[] NoTexts => [];

    private static IEnumerable<byte[]> GetBytes()
    {
        yield return [(byte)'a'];
        yield return [0xFF];
    }

    // The name is optional
    private static IEnumerable<(string? Name, byte[] Data)> GetNamedBytes() => [("first", [1]), ("two\nlines", [2]), (null, "a"u8.ToArray())];

    private static IEnumerable<string> GetOverloaded() => ["no parameter"];

    private static IEnumerable<string> GetOverloaded(int count) => [count.ToString(System.Globalization.CultureInfo.InvariantCulture)];

    [FuzzTarget, FuzzSeedSource(nameof(GetBytes))]
    private static void PrivateMethod(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(Texts))]
    private static void PrivateProperty(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(s_memories))]
    private static void PrivateField(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(Array))]
    private static void PublicArray(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource("Shared", MemberType = typeof(SharedSources))]
    private static void OtherType(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(GetOverloaded))]
    private static void Overloaded(string text) => _ = GetOverloaded(text.Length);

    [FuzzTarget, FuzzSeedSource(nameof(GetNamedBytes))]
    private static void NamedBytes(string text) => _ = text;

    [FuzzTarget("named"), FuzzSeedSource(nameof(NamedMemories))]
    private static void NamedMemoriesTarget(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(NamedTexts))]
    private static void NamedTextsTarget(string text) => _ = text;

    [FuzzTarget]
    [FuzzSeed("attribute")]
    [FuzzSeedSource(nameof(GetBytes))]
    [FuzzSeedSource("Shared", MemberType = typeof(SharedSources))]
    private static void Several(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(NoTexts)), FuzzDictionary(nameof(NoTexts))]
    private static void Empty(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(GetBytes))]
    private static void BinaryDictionary(ReadOnlySpan<byte> data) => _ = data.Length;

    [FuzzTarget]
    [FuzzDictionary(nameof(GetBytes))]
    [FuzzDictionary(nameof(s_memories))]
    [FuzzDictionary(nameof(Texts))]
    [FuzzDictionary(nameof(Array))]
    [FuzzDictionary("Shared", MemberType = typeof(SharedSources))]
    private static void SeveralDictionaries(string text) => _ = text;
}

internal static class SharedSources
{
    private static IEnumerable<string> Shared { get; } = ["shared"];
}

public static class LazyTargets
{
    private static int s_seedReads;
    private static int s_dictionaryReads;

    public static int SeedReads => Volatile.Read(ref s_seedReads);

    public static int DictionaryReads => Volatile.Read(ref s_dictionaryReads);

    private static byte[][] Tokens
    {
        get
        {
            Interlocked.Increment(ref s_dictionaryReads);
            return [[2]];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        Interlocked.Increment(ref s_seedReads);
        return [("lazy", [1])];
    }

    [FuzzTarget, FuzzSeedSource(nameof(GetSeeds)), FuzzDictionary(nameof(Tokens))]
    private static void Lazy(string text) => _ = text;
}

public sealed class InvalidSourceTargets
{
    private readonly byte[][] _field = [];

    private byte[][] Property => _field;

    private byte[][] GetInstance() => _field;

    private static byte[][] GetWithParameter(int value) => [[(byte)value]];

    private static byte[][] WriteOnlyProperty
    {
        set => _ = value;
    }

    private static byte[] OneInputMember => [1];

    private static string OneTextMember => "text";

    private static int[] Integers => [1];

    private static (string Name, byte[] Data)[] NamedTokens => [("name", [1])];

    private static byte[][]? NullMember => null;

    private static byte[]?[] NullItemMember => [[1], null];

    private static (string Name, byte[]? Data)[] NullNamedMember => [("name", null)];

    private static byte[][] GetThrowing() => throw new InvalidOperationException("Cannot compute the seeds");

    private static class Nested;

    private static class Generic<T>
    {
        public static T[] Values => [];
    }

    [FuzzTarget, FuzzSeedSource("DoesNotExist")]
    private static void MissingSeeds(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource("GetBytes", MemberType = typeof(SharedSources))]
    private static void MissingInOtherType(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource("")]
    private static void EmptyName(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(Nested))]
    private static void NotAValueMember(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(GetInstance))]
    private static void InstanceMethod(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(_field))]
    private static void InstanceField(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(Property))]
    private static void InstanceProperty(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(GetWithParameter))]
    private static void WithParameter(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(WriteOnlyProperty))]
    private static void WriteOnly(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(OneInputMember))]
    private static void OneInput(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(OneTextMember))]
    private static void OneText(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(Integers))]
    private static void WrongItem(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(NamedTokens))]
    private static void NamedDictionary(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource("Values", MemberType = typeof(Generic<>))]
    private static void OpenGenericType(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(GetThrowing))]
    private static void Throwing(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(NullMember))]
    private static void NullCollection(string text) => _ = text;

    [FuzzTarget, FuzzDictionary(nameof(NullItemMember))]
    private static void NullItem(string text) => _ = text;

    [FuzzTarget, FuzzSeedSource(nameof(NullNamedMember))]
    private static void NullNamedItem(string text) => _ = text;
}
