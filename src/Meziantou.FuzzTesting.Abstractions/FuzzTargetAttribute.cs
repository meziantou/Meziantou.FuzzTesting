namespace Meziantou.FuzzTesting;

/// <summary>
/// Marks a static method as a fuzz target. The method can take a <see cref="FuzzInput"/>,
/// typed parameters decoded from the input, or both (the <see cref="FuzzInput"/> must be last).
/// </summary>
/// <example>
/// <code>
/// [FuzzTarget(MaxLength = 4096, IgnoredExceptions = [typeof(FormatException)])]
/// public static void ParseHeader(FuzzInput input)
/// {
///     var name = input.ReadString(maxLength: 32);
///     var version = input.ReadInt32();
///     MyParser.Parse(name, version, input.ReadRemainingBytes());
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class FuzzTargetAttribute : Attribute
{
    public FuzzTargetAttribute()
    {
    }

    public FuzzTargetAttribute(string name)
    {
        Name = name;
    }

    /// <summary>Name used to select the target from the command line. Defaults to the method name.</summary>
    public string? Name { get; }

    /// <summary>Maximum input length in bytes. 0 means the engine default (4096).</summary>
    public int MaxLength { get; set; }

    /// <summary>Exception types (and derived types) that are expected and not reported as crashes.</summary>
    public Type[]? IgnoredExceptions { get; set; }

    /// <summary>Maximum duration of one execution in milliseconds. 0 means the engine default.</summary>
    public int TimeoutMs { get; set; }

    /// <summary>Memory limit of the process running the target, in MB. 0 means the engine default.</summary>
    public int MemoryLimitMB { get; set; }

    /// <summary>Maximum memory allocated by a single execution, in MB. 0 means the engine default.</summary>
    public int MallocLimitMB { get; set; }

    /// <summary>Stack size of the thread running the target, in KB. 0 means the engine default (1 MB).</summary>
    public int StackSizeKB { get; set; }
}
