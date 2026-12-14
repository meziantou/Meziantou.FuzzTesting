namespace Meziantou.FuzzTesting;

/// <summary>
/// A fuzz target defined at run time, returned by a member marked with <see cref="FuzzTargetProviderAttribute"/>: for
/// the projects that keep their targets in lists, for instance to run them with libFuzzer too, instead of one method
/// marked with <see cref="FuzzTargetAttribute"/> per target.
/// </summary>
public sealed class FuzzTargetDefinition
{
    // The folders of a target are named Type.Name, and a target selected by Type.Name is found from the last dot
    private static readonly char[] InvalidNameChars = ['.', '/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> is empty, starts or ends with a space, or contains a character that can't be in the name of
    /// a folder, or a dot.
    /// </exception>
    public FuzzTargetDefinition(string name, FuzzTargetCallback callback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(callback);
        if (name.Trim().Length != name.Length || name.AsSpan().IndexOfAny(InvalidNameChars) >= 0 || name.Any(char.IsControl))
            throw new ArgumentException($"The name of a fuzz target is part of the names of its folders: it can't start or end with a space, nor contain a dot or one of \\/:*?\"<>|, but is '{name}'.", nameof(name));

        Name = name;
        Callback = callback;
    }

    /// <summary>
    /// The name used to select the target from the command line. The folders of the target are named
    /// <c>ProviderType.Name</c>, after the type that declares the provider: it contains no dot, nor a character that can't
    /// be in the name of a folder.
    /// </summary>
    public string Name { get; }

    /// <summary>The code to fuzz, called with each input.</summary>
    public FuzzTargetCallback Callback { get; }

    /// <summary>The inputs to start fuzzing from, like <see cref="FuzzSeedAttribute"/>. Enumerated when the target is fuzzed, not when the targets are listed.</summary>
    public IEnumerable<byte[]> Seeds { get; init; } = [];

    /// <summary>The tokens the fuzzer inserts into the inputs (keywords, punctuation, magic numbers), like the entries of a <c>--dict</c> file.</summary>
    public IEnumerable<byte[]> Dictionary { get; init; } = [];

    /// <summary>Maximum input length in bytes. 0 means the engine default (4096).</summary>
    public int MaxLength { get; init; }

    /// <summary>Exception types (and derived types) that are expected and not reported as crashes.</summary>
    public IReadOnlyList<Type> IgnoredExceptions { get; init; } = [];

    /// <summary>Maximum duration of one execution in milliseconds. 0 means the engine default.</summary>
    public int TimeoutMs { get; init; }

    /// <summary>Memory limit of the process running the target, in MB. 0 means the engine default.</summary>
    public int MemoryLimitMB { get; init; }

    /// <summary>Maximum memory allocated by a single execution, in MB. 0 means the engine default.</summary>
    public int MallocLimitMB { get; init; }

    /// <summary>Stack size of the thread running the target, in KB. 0 means the engine default (1 MB).</summary>
    public int StackSizeKB { get; init; }

    public override string ToString() => Name;
}
