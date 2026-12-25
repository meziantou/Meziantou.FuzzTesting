using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace SelfFuzz;

public static class MutatorTargets
{
    /// <summary>
    /// A mutator never throws, never returns more than the maximum size (the buffer has this size: writing after it throws), and
    /// its result depends only on the input and on the seed, not on the bytes left in the buffer after the input.
    /// </summary>
    [FuzzTarget(MaxLength = 512)]
    [FuzzSeedSource(nameof(RandomInputs.Large), MemberType = typeof(RandomInputs))]
    public static void Mutate(FuzzInput input)
    {
        var mutator = Mutators.Default[input.ReadByte() % Mutators.Default.Count];
        var seed = input.ReadInt32();
        var isReadLogValid = input.ReadBoolean();
        var words = Enumerable.Range(0, 4).Select(_ => input.ReadVariableLengthBytes(maxLength: 16)).ToArray();
        var other = input.ReadVariableLengthBytes(maxLength: 64);
        var script = ReadScript.Read(input);
        var extraSize = (int)input.ReadByte();
        var data = input.ReadRemainingBytes();
        var maxSize = data.Length + extraSize;

        var first = Run(filler: 0);
        var second = Run(filler: 0xA5);
        if (!first.AsSpan().SequenceEqual(second))
            throw new InvalidOperationException($"{mutator.Name} gives {Format(first)} then {Format(second)}");

        byte[]? Run(byte filler)
        {
            var context = new MutationContext(new Random(seed)) { ReadLog = script.Run(data).Reads, IsReadLogValid = isReadLogValid, Corpus = new Corpus(directory: null) };
            context.ManualDictionary.Add(words[0]);
            context.LiteralDictionary.Add(words[1]);
            context.CmpDictionary.Add(words[2]);
            context.PersistentAutoDictionary.Add(words[3]);
            context.Corpus.Add(other, [1], TimeSpan.Zero, writeToDisk: false);

            var buffer = new byte[maxSize];
            buffer.AsSpan().Fill(filler);
            data.CopyTo(buffer, 0);
            var size = mutator.Mutate(buffer, data.Length, maxSize, context);
            if (size < -1 || size > maxSize)
                throw new InvalidOperationException($"{mutator.Name} returned the size {size}, with a maximum of {maxSize}");

            return size < 0 ? null : buffer[..size];
        }
    }

    private static string Format(byte[]? data) => data is null ? "nothing" : Convert.ToHexString(data);
}
