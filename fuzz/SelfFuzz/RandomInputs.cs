namespace SelfFuzz;

/// <summary>Seeds for the targets that read a structure from the input: the same ones in each run.</summary>
internal static class RandomInputs
{
    public static IEnumerable<byte[]> Small => Create(count: 20, length: 16);

    public static IEnumerable<byte[]> Large => Create(count: 100, length: 256);

    private static IEnumerable<byte[]> Create(int count, int length)
    {
        var random = new Random(42);
        for (var i = 0; i < count; i++)
        {
            var data = new byte[length];
            random.NextBytes(data);
            yield return data;
        }
    }
}
