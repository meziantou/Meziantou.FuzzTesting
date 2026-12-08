namespace Meziantou.FuzzTesting;

/// <summary>
/// A custom mutator: changes the inputs of a fuzz target with knowledge of their format, like libFuzzer's
/// <c>LLVMFuzzerCustomMutator</c> and <c>LLVMFuzzerCustomCrossOver</c>. Register it with
/// <see cref="FuzzMutatorAttribute"/>. It must have a public parameterless constructor.
/// </summary>
/// <remarks>
/// <para>
/// The fuzzer alternates the custom mutations with its own (see <see cref="FuzzMutatorAttribute.Probability"/>), so
/// the mutator doesn't have to change bytes at random: it can focus on producing valid inputs (parse the input, change
/// a node, write it back). When the input can't be parsed, return it unchanged or produce a new valid input.
/// </para>
/// <para>
/// The mutator runs in the process of the target, one call at a time. Use the <see cref="Random"/> it is given for all the
/// random choices, so a run started with the same seed makes the same mutations.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// public sealed class JsonMutator : IFuzzMutator
/// {
///     public int Mutate(Span&lt;byte&gt; data, int size, int maxSize, Random random)
///     {
///         var node = TryParse(data[..size]) ?? new JsonObject();
///         MutateNode(node, random);
///         var bytes = JsonSerializer.SerializeToUtf8Bytes(node);
///         if (bytes.Length > maxSize)
///             return size; // Keep the input
///
///         bytes.CopyTo(data);
///         return bytes.Length;
///     }
/// }
/// </code>
/// </example>
public interface IFuzzMutator
{
    /// <summary>
    /// Mutates the input <c>data[..size]</c> in place. <paramref name="data"/> has room for <paramref name="maxSize"/>
    /// bytes. Returns the new size, between 0 and <paramref name="maxSize"/>.
    /// </summary>
    int Mutate(Span<byte> data, int size, int maxSize, Random random);

    /// <summary>
    /// Combines two inputs of the corpus into <paramref name="output"/>. Returns the size of the result, between 0 and
    /// <c>output.Length</c>, or -1 to let the fuzzer use its own cross-over. Not implemented by default.
    /// </summary>
    int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random) => -1;
}
