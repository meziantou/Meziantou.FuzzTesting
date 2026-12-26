namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>
/// The features of a corpus entry, stored as the differences between consecutive features (LEB128). The features are
/// sorted and close to each other, so most of them take 1 byte instead of 4: each fuzzer keeps the features of its whole
/// corpus (thousands of entries with 10,000 features or more), and the fuzzers of <c>--jobs</c> share the process.
/// </summary>
internal readonly struct CompactFeatures
{
    private readonly byte[] _data;

    /// <param name="features">The features. Any order is supported, but only sorted features are compact.</param>
    public CompactFeatures(ReadOnlySpan<int> features)
    {
        Count = features.Length;

        // Compute the size first: the array is kept as long as the entry, so it must not have free space
        var size = 0;
        var previous = 0;
        foreach (var feature in features)
        {
            var delta = unchecked((uint)(feature - previous));
            previous = feature;
            do
            {
                size++;
                delta >>= 7;
            }
            while (delta != 0);
        }

        _data = new byte[size];
        var index = 0;
        previous = 0;
        foreach (var feature in features)
        {
            var delta = unchecked((uint)(feature - previous));
            previous = feature;
            while (delta >= 0x80)
            {
                _data[index++] = (byte)(delta | 0x80);
                delta >>= 7;
            }

            _data[index++] = (byte)delta;
        }
    }

    public int Count { get; }

    /// <summary>The number of bytes used to store the features.</summary>
    public int Size => _data.Length;

    public int[] ToArray()
    {
        var result = new int[Count];
        var index = 0;
        foreach (var feature in this)
        {
            result[index++] = feature;
        }

        return result;
    }

    public Enumerator GetEnumerator() => new(_data);

    public ref struct Enumerator
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _index;

        internal Enumerator(ReadOnlySpan<byte> data) => _data = data;

        public int Current { get; private set; }

        public bool MoveNext()
        {
            if (_index >= _data.Length)
                return false;

            uint delta = 0;
            var shift = 0;
            byte value;
            do
            {
                value = _data[_index++];
                delta |= (uint)(value & 0x7F) << shift;
                shift += 7;
            }
            while (value >= 0x80);

            Current = unchecked(Current + (int)delta);
            return true;
        }
    }
}
