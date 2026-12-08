using Meziantou.FuzzTesting.Engine.Mutations;

namespace Meziantou.FuzzTesting.Tests;

public sealed class MutationDispatcherTests
{
    private sealed class NamedMutator(string name) : IMutator
    {
        public string Name => name;

        public int Mutate(Span<byte> data, int size, int maxSize, MutationContext context)
        {
            data[0]++;
            return size;
        }
    }

    private static MutationDispatcher CreateDispatcher(bool adaptive)
    {
        IMutator[] mutators = [new NamedMutator("Good"), new NamedMutator("Bad1"), new NamedMutator("Bad2"), new NamedMutator("Bad3")];
        return new MutationDispatcher(new MutationContext(new Random(1)), mutators) { Adaptive = adaptive };
    }

    /// <summary>Applies single mutations, and credits those of "Good" one time in 10.</summary>
    private static Dictionary<string, int> Run(MutationDispatcher dispatcher, int count)
    {
        var data = new byte[8];
        var random = new Random(2);
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            dispatcher.StartSequence(readLog: null);
            dispatcher.Mutate(data, data.Length, data.Length);
            var name = dispatcher.Sequence[0];
            uses[name] = uses.GetValueOrDefault(name) + 1;
            if (name == "Good" && random.Next(10) == 0)
            {
                dispatcher.RecordSuccess();
            }
        }

        return uses;
    }

    [Fact]
    public void Adaptive_ChoosesTheMutatorsThatFindNewInputsMoreOften()
    {
        var dispatcher = CreateDispatcher(adaptive: true);
        Run(dispatcher, MutationDispatcher.WeightUpdateInterval * 4);

        var probabilities = dispatcher.GetProbabilities().ToDictionary(p => p.Name, p => p.Probability, StringComparer.Ordinal);
        Assert.Equal(1, probabilities.Values.Sum(), precision: 6);
        Assert.True(probabilities["Good"] > 0.5, $"Good: {probabilities["Good"]}");

        // The exploration share keeps every mutator in use
        var minimum = MutationDispatcher.Exploration / probabilities.Count;
        Assert.All(probabilities.Values, p => Assert.True(p >= minimum - 1e-9, $"{p} < {minimum}"));

        var uses = Run(dispatcher, 10_000);
        Assert.True(uses["Good"] > uses["Bad1"] * 3, $"Good {uses["Good"]}, Bad1 {uses["Bad1"]}");
    }

    [Fact]
    public void NotAdaptive_ChoosesUniformly()
    {
        var dispatcher = CreateDispatcher(adaptive: false);
        Run(dispatcher, MutationDispatcher.WeightUpdateInterval * 4);
        Assert.All(dispatcher.GetProbabilities(), p => Assert.Equal(0.25, p.Probability, precision: 6));
    }

    [Fact]
    public void WithoutSuccess_ChoosesUniformly()
    {
        var dispatcher = CreateDispatcher(adaptive: true);
        var data = new byte[8];
        for (var i = 0; i < MutationDispatcher.WeightUpdateInterval * 2; i++)
        {
            dispatcher.StartSequence(readLog: null);
            dispatcher.Mutate(data, data.Length, data.Length);
        }

        Assert.All(dispatcher.GetProbabilities(), p => Assert.Equal(0.25, p.Probability, precision: 6));
    }
}
