namespace Meziantou.FuzzTesting.Tests;

public sealed class FuzzTargetAttributeTests
{
    [FuzzTarget("custom", MaxLength = 10, IgnoredExceptions = [typeof(FormatException)], TimeoutMs = 1, MemoryLimitMB = 2, MallocLimitMB = 3, StackSizeKB = 4)]
    private static void Target(FuzzInput input) => _ = input;

    [Fact]
    public void AttributeCanBeReadThroughReflection()
    {
        var attribute = (FuzzTargetAttribute?)Attribute.GetCustomAttribute(typeof(FuzzTargetAttributeTests).GetMethod(nameof(Target), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!, typeof(FuzzTargetAttribute));
        Assert.NotNull(attribute);
        Assert.Equal("custom", attribute.Name);
        Assert.Equal(10, attribute.MaxLength);
        Assert.Equal([typeof(FormatException)], attribute.IgnoredExceptions);
        Assert.Equal(1, attribute.TimeoutMs);
        Assert.Equal(2, attribute.MemoryLimitMB);
        Assert.Equal(3, attribute.MallocLimitMB);
        Assert.Equal(4, attribute.StackSizeKB);
    }
}
