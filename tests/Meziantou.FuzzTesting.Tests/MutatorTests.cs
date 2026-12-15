using Meziantou.FuzzTesting.Engine.Fuzzing;
using Meziantou.FuzzTesting.Engine.Mutations;

namespace Meziantou.FuzzTesting.Tests;

public sealed class MutatorTests
{
    public static TheoryData<string> MutatorNames()
    {
        var data = new TheoryData<string>();
        foreach (var mutator in Mutators.Default)
        {
            data.Add(mutator.Name);
        }

        return data;
    }

    private static IMutator GetMutator(string name) => Mutators.Default.Single(m => m.Name == name);

    private static MutationContext CreateContext(int seed)
    {
        var context = new MutationContext(new Random(seed));
        context.ManualDictionary.Add("manual"u8);
        context.CmpDictionary.Add("cmp\\word"u8);
        context.PersistentAutoDictionary.Add([0xFF, 0x00, 0xFF]);
        context.LiteralDictionary.Add("literal"u8);
        var corpus = new Corpus(directory: null);
        corpus.Add([1, 2, 3, 4, 5], [1], TimeSpan.Zero, writeToDisk: false);
        corpus.Add("hello world"u8.ToArray(), [2], TimeSpan.Zero, writeToDisk: false);
        context.Corpus = corpus;
        context.ReadLog =
        [
            new FuzzInputRead(0, 4, FuzzInputReadKind.Int32),
            new FuzzInputRead(4, 1, FuzzInputReadKind.Boolean),
            new FuzzInputRead(5, 2, FuzzInputReadKind.IntegerInRange, 10, 20),
            new FuzzInputRead(7, 3, FuzzInputReadKind.String),
            new FuzzInputRead(10, 6, FuzzInputReadKind.RemainingBytes),
        ];
        context.IsReadLogValid = true;
        return context;
    }

    [Theory]
    [MemberData(nameof(MutatorNames))]
    public void Mutate_RespectsMaxSize(string name)
    {
        var mutator = GetMutator(name);
        var random = new Random(42);
        for (var i = 0; i < 5000; i++)
        {
            var context = CreateContext(i);
            var maxSize = random.Next(0, 64);
            var size = random.Next(0, maxSize + 1);
            if (i % 7 == 0)
            {
                maxSize = 16;
                size = 16; // Matches the read log
            }

            // The span is exactly maxSize long: writing past it throws
            var data = new byte[maxSize];
            random.NextBytes(data.AsSpan(0, size));
            var newSize = mutator.Mutate(data, size, maxSize, context);
            Assert.InRange(newSize, -1, maxSize);
        }
    }

    [Theory]
    [MemberData(nameof(MutatorNames))]
    public void Mutate_IsDeterministicForSeed(string name)
    {
        var mutator = GetMutator(name);
        for (var seed = 0; seed < 50; seed++)
        {
            var (first, firstSize) = Run(seed);
            var (second, secondSize) = Run(seed);
            Assert.Equal(firstSize, secondSize);
            Assert.Equal(first, second);
        }

        (byte[] Data, int Size) Run(int seed)
        {
            var context = CreateContext(seed);
            var data = new byte[64];
            for (var i = 0; i < 16; i++)
            {
                data[i] = (byte)(i * 7);
            }

            var size = mutator.Mutate(data, 16, 64, context);
            return (data, size);
        }
    }

    [Theory]
    [MemberData(nameof(MutatorNames))]
    public void Mutate_ChangesTheInputMostOfTheTime(string name)
    {
        // ShuffleBytes/CopyPart can produce the same bytes on uniform data: use distinct bytes. Several lines, for the text mutators
        var mutator = GetMutator(name);
        var changed = 0;
        var applied = 0;
        for (var seed = 0; seed < 200; seed++)
        {
            var context = CreateContext(seed);
            var data = new byte[64];
            "ab12\ncd34\nef56gh"u8.CopyTo(data);

            var original = data.AsSpan(0, 16).ToArray();
            var size = mutator.Mutate(data, 16, 64, context);
            if (size < 0)
                continue;

            applied++;
            if (size != 16 || !data.AsSpan(0, 16).SequenceEqual(original))
                changed++;
        }

        Assert.True(applied > 0, "The mutator was never applied");
        Assert.True(changed >= applied / 2, $"Only {changed}/{applied} mutations changed the input");
    }

    [Fact]
    public void SpliceLines_InsertsWholeLinesOfAnotherEntry()
    {
        var input = "[tls]\nmode=strict\n"u8.ToArray();
        var donor = "[server]\nport=8443\n"u8.ToArray();
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 0; seed < 300; seed++)
        {
            var context = new MutationContext(new Random(seed));
            var corpus = new Corpus(directory: null);
            corpus.Add(input, [1], TimeSpan.Zero, writeToDisk: false);
            corpus.Add(donor, [2], TimeSpan.Zero, writeToDisk: false);
            context.Corpus = corpus;
            var data = new byte[128];
            input.CopyTo(data, 0);
            var size = new SpliceLinesMutator().Mutate(data, input.Length, data.Length, context);
            if (size < 0)
                continue;

            var text = System.Text.Encoding.UTF8.GetString(data, 0, size);
            results.Add(text);

            // Every line is a line of one of the inputs
            Assert.All(text.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.Contains(line, new[] { "[tls]", "mode=strict", "[server]", "port=8443" }));
        }

        Assert.Contains("[server]\nport=8443\n[tls]\nmode=strict\n", results);
        Assert.Contains("[tls]\nmode=strict\n[server]\nport=8443\n", results);
    }

    [Fact]
    public void SpliceLines_BinaryInput_NotApplicable()
    {
        var context = CreateContext(0);
        var data = new byte[32];
        Assert.Equal(-1, new SpliceLinesMutator().Mutate(data, 16, 32, context));
    }

    [Fact]
    public void EditLines_SwapsAndCopiesLines()
    {
        var input = "a=1\nb=2\nc=3\n"u8.ToArray();
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 0; seed < 300; seed++)
        {
            var context = new MutationContext(new Random(seed));
            var data = new byte[64];
            input.CopyTo(data, 0);
            var size = new EditLinesMutator().Mutate(data, input.Length, data.Length, context);
            if (size >= 0)
            {
                results.Add(System.Text.Encoding.UTF8.GetString(data, 0, size));
            }
        }

        Assert.Contains("b=2\na=1\nc=3\n", results);
        Assert.Contains("a=1\nb=2\na=1\nc=3\n", results);
        Assert.Contains("a=1\nc=3\n", results);
    }

    [Fact]
    public void Tokens_InsertsAWordAsANewToken()
    {
        var input = "begin transaction"u8.ToArray();
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 0; seed < 300; seed++)
        {
            var context = new MutationContext(new Random(seed));
            context.CmpDictionary.Add("isolation"u8);
            var data = new byte[64];
            input.CopyTo(data, 0);
            var size = new TokensMutator().Mutate(data, input.Length, data.Length, context);
            if (size >= 0)
            {
                results.Add(System.Text.Encoding.UTF8.GetString(data, 0, size));
            }
        }

        Assert.Contains("begin transaction isolation", results);
        Assert.Contains("begin isolation", results);
        Assert.Contains("isolation transaction", results);
    }

    [Fact]
    public void Tokens_FillsAnEmptyValue()
    {
        var input = "[tls]\nmode=\n"u8.ToArray();
        var results = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 0; seed < 300; seed++)
        {
            var context = new MutationContext(new Random(seed));
            context.CmpDictionary.Add("strict"u8);
            var data = new byte[64];
            input.CopyTo(data, 0);
            var size = new TokensMutator().Mutate(data, input.Length, data.Length, context);
            if (size >= 0)
            {
                results.Add(System.Text.Encoding.UTF8.GetString(data, 0, size));
            }
        }

        Assert.Contains("[tls]\nmode=strict\n", results);
    }

    [Fact]
    public void EraseBytes_EmptyInput_NotApplicable()
    {
        var context = CreateContext(0);
        Assert.Equal(-1, new EraseBytesMutator().Mutate(new byte[8], 0, 8, context));
    }

    [Fact]
    public void InsertByte_FullInput_NotApplicable()
    {
        var context = CreateContext(0);
        Assert.Equal(-1, new InsertByteMutator().Mutate(new byte[8], 8, 8, context));
    }

    [Fact]
    public void Dictionary_InsertsWord()
    {
        var context = new MutationContext(new Random(1));
        context.ManualDictionary.Add("MAGIC"u8);
        var mutator = new DictionaryMutator("ManualDict", c => c.ManualDictionary);
        var data = new byte[32];
        var size = mutator.Mutate(data, 0, 32, context);
        Assert.Equal("MAGIC"u8.ToArray(), data[..size]);
        Assert.Equal("MAGIC"u8.ToArray(), context.LastDictionaryWord);
    }

    [Fact]
    public void Dictionary_Empty_NotApplicable()
    {
        var context = new MutationContext(new Random(1));
        var mutator = new DictionaryMutator("CmpDict", c => c.CmpDictionary);
        Assert.Equal(-1, mutator.Mutate(new byte[32], 4, 32, context));
    }

    [Fact]
    public void CrossOver_NeedsTwoEntries()
    {
        var context = new MutationContext(new Random(1)) { Corpus = new Corpus(directory: null) };
        context.Corpus.Add([1, 2, 3], [1], TimeSpan.Zero, writeToDisk: false);
        Assert.Equal(-1, new CrossOverMutator().Mutate(new byte[32], 4, 32, context));
    }

    [Fact]
    public void TypedField_InvalidReadLog_NotApplicable()
    {
        var context = CreateContext(0);
        context.IsReadLogValid = false;
        Assert.Equal(-1, new TypedFieldMutator().Mutate(new byte[32], 16, 32, context));
    }

    [Fact]
    public void TypedField_IntegerInRange_StaysInRange()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var context = new MutationContext(new Random(seed))
            {
                ReadLog = [new FuzzInputRead(0, 1, FuzzInputReadKind.IntegerInRange, 10, 20)],
                IsReadLogValid = true,
            };

            var data = new byte[4];
            Assert.Equal(4, new TypedFieldMutator().Mutate(data, 4, 4, context));
            Assert.InRange(data[0], 0, 10);
        }
    }

    [Fact]
    public void TypedField_FlagsEnum_ChangesTheMask()
    {
        var changed = 0;
        for (var seed = 0; seed < 200; seed++)
        {
            var context = new MutationContext(new Random(seed))
            {
                ReadLog = [new FuzzInputRead(0, 1, FuzzInputReadKind.FlagsEnum, 0, 7)],
                IsReadLogValid = true,
            };

            var data = new byte[] { 0b101, 42 };
            Assert.Equal(2, new TypedFieldMutator().Mutate(data, 2, 2, context));
            Assert.Equal(42, data[1]);
            if ((data[0] & 0b111) != 0b101)
                changed++;
        }

        Assert.True(changed > 100, $"The mask changed {changed} times");
    }

    [Fact]
    public void InputFields_FlagsEnum_Size()
    {
        Assert.Equal(1, InputFields.GetSize(new FuzzInputRead(0, 0, FuzzInputReadKind.FlagsEnum, 0, 7)));
        Assert.Equal(2, InputFields.GetSize(new FuzzInputRead(0, 0, FuzzInputReadKind.FlagsEnum, 0, (1 << 9) - 1)));
        Assert.Equal(8, InputFields.GetSize(new FuzzInputRead(0, 0, FuzzInputReadKind.FlagsEnum, 0, -1)));
    }

    [Fact]
    public void TypedField_String_KeepsVariableLengthEncoding()
    {
        // "abc" followed by the terminator, then an int
        var input = "abc\\\0"u8.ToArray().Concat(new byte[] { 1, 0, 0, 0 }).ToArray();
        var context = new MutationContext(new Random(3))
        {
            ReadLog = [new FuzzInputRead(0, 5, FuzzInputReadKind.String), new FuzzInputRead(5, 4, FuzzInputReadKind.Int32)],
            IsReadLogValid = true,
        };
        context.ManualDictionary.Add("a\\b"u8);

        var data = new byte[64];
        input.CopyTo(data, 0);
        var size = TypedFieldMutatorApplyString(data, input.Length, context);

        var fuzzInput = new FuzzInput(data[..size]);
        Assert.Equal("a\\b", fuzzInput.ReadString(100));
        Assert.Equal(1, fuzzInput.ReadInt32());

        static int TypedFieldMutatorApplyString(byte[] data, int size, MutationContext context)
        {
            // The mutator picks the field randomly: retry until the string field is picked
            var original = data.ToArray();
            for (var i = 0; i < 100; i++)
            {
                original.CopyTo(data, 0);
                var newSize = new TypedFieldMutator().Mutate(data, size, data.Length, context);
                if (newSize != size)
                    return newSize;
            }

            throw new InvalidOperationException("The string field was never mutated");
        }
    }


    [Fact]
    public void Unicode_EdgeCases_ValidUtf8First()
    {
        var cases = UnicodeMutator.EdgeCases;
        Assert.All(cases.Take(UnicodeMutator.ValidEdgeCaseCount), value => Assert.True(System.Text.Unicode.Utf8.IsValid(value)));
        Assert.All(cases.Skip(UnicodeMutator.ValidEdgeCaseCount), value => Assert.False(System.Text.Unicode.Utf8.IsValid(value)));
        Assert.All(cases, value => Assert.DoesNotContain((byte)'\\', value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unicode_InsertsBetweenCharactersOfVariableLengthString(bool lossless)
    {
        // "aé\\b", the terminator, then an int
        byte[] input = [(byte)'a', 0xC3, 0xA9, (byte)'\\', (byte)'\\', (byte)'b', (byte)'\\', 0, 42, 0, 0, 0];
        var read = new FuzzInputRead(0, 8, FuzzInputReadKind.String, Minimum: lossless ? 1 : 0);
        var encoding = lossless ? LosslessUtf8Encoding.Instance : null;
        var inserted = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = 0; seed < 500; seed++)
        {
            var data = new byte[64];
            input.CopyTo(data, 0);
            var context = new MutationContext(new Random(seed));
            var size = UnicodeMutator.Insert(data, input.Length, data.Length, read, context);
            Assert.True(size > input.Length);

            // The characters of the string are kept, with one more value between two of them, and the int after it
            var fuzzInput = new FuzzInput(data[..size]);
            var text = fuzzInput.ReadString(encoding: encoding);
            Assert.Equal(42, fuzzInput.ReadInt32());
            var value = (encoding ?? System.Text.Encoding.UTF8).GetString(context.LastDictionaryWord!);
            var index = text.IndexOf(value, StringComparison.Ordinal);
            Assert.True(index >= 0, text);
            Assert.Equal("a\u00E9\\b", text.Remove(index, value.Length));
            inserted.Add(value);
        }

        // The surrogates only in the strings decoded with LosslessUtf8Encoding
        Assert.Equal(lossless, inserted.Contains("\uD800"));
        Assert.Contains("\0", inserted);
    }
    [Fact]
    public void Unicode_OnlyStringReads()
    {
        // No string read: not applicable
        var context = new MutationContext(new Random(1))
        {
            ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32), new FuzzInputRead(4, 4, FuzzInputReadKind.RemainingBytes)],
            IsReadLogValid = true,
        };
        Assert.Equal(-1, new UnicodeMutator().Mutate(new byte[16], 8, 16, context));

        // The bytes before the string read are kept
        context.ReadLog = [new FuzzInputRead(0, 4, FuzzInputReadKind.Int32), new FuzzInputRead(4, 4, FuzzInputReadKind.RemainingString)];
        for (var seed = 0; seed < 50; seed++)
        {
            context = new MutationContext(new Random(seed)) { ReadLog = context.ReadLog, IsReadLogValid = true };
            var data = new byte[16];
            new byte[] { 1, 2, 3, 4, (byte)'a', (byte)'b', (byte)'c', (byte)'d' }.CopyTo(data, 0);
            var size = new UnicodeMutator().Mutate(data, 8, 16, context);
            Assert.True(size > 8);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, data[..4]);
        }

        // Without a valid read log
        context.IsReadLogValid = false;
        Assert.Equal(-1, new UnicodeMutator().Mutate(new byte[16], 8, 16, context));
    }

    [Fact]
    public void EncodeVariableLength_RoundTrips()
    {
        var value = "x\\y\\"u8.ToArray();
        var encoded = TypedFieldMutator.EncodeVariableLength(value, terminate: true).Concat(new byte[] { 42 }).ToArray();
        var input = new FuzzInput(encoded);
        Assert.Equal(value, input.ReadVariableLengthBytes(100));
        Assert.Equal(42, input.ReadByte());
    }

    [Fact]
    public void ChangeAsciiInteger_ChangesNumber()
    {
        var found = false;
        for (var seed = 0; seed < 50 && !found; seed++)
        {
            var context = new MutationContext(new Random(seed));
            var data = new byte[32];
            "id=1234;"u8.CopyTo(data);
            var size = new ChangeAsciiIntegerMutator().Mutate(data, 8, 32, context);
            Assert.True(size > 0);
            var text = System.Text.Encoding.ASCII.GetString(data, 0, size);
            Assert.StartsWith("id=", text, StringComparison.Ordinal);
            Assert.EndsWith(";", text, StringComparison.Ordinal);
            found = text != "id=1234;";
        }

        Assert.True(found);
    }

    [Fact]
    public void ChangeAsciiInteger_NoDigit_NotApplicable()
    {
        var context = new MutationContext(new Random(0));
        var data = new byte[32];
        "abc"u8.CopyTo(data);
        Assert.Equal(-1, new ChangeAsciiIntegerMutator().Mutate(data, 3, 32, context));
    }

    [Fact]
    public void Dispatcher_RecordsSequence()
    {
        var context = CreateContext(5);
        var dispatcher = new MutationDispatcher(context);
        dispatcher.StartSequence(context.ReadLog);
        var data = new byte[64];
        var size = 16;
        for (var i = 0; i < 5; i++)
        {
            size = dispatcher.Mutate(data, size, 64);
            Assert.InRange(size, 0, 64);
        }

        Assert.Equal(5, dispatcher.Sequence.Count);
        Assert.Equal(string.Join('-', dispatcher.Sequence), dispatcher.FormatSequence());

        dispatcher.StartSequence(null);
        Assert.Empty(dispatcher.Sequence);
        Assert.False(context.IsReadLogValid);
    }

    [Fact]
    public void Dispatcher_EmptyInputAndNothingApplicable_InsertsByte()
    {
        var context = new MutationContext(new Random(0));
        var dispatcher = new MutationDispatcher(context, [new EraseBytesMutator()]);
        dispatcher.StartSequence(null);
        var data = new byte[4];
        Assert.Equal(1, dispatcher.Mutate(data, 0, 4));
        Assert.Equal(["InsertByte"], dispatcher.Sequence);
    }

    [Fact]
    public void Dispatcher_FullAndNothingApplicable_KeepsSize()
    {
        var context = new MutationContext(new Random(0));
        var dispatcher = new MutationDispatcher(context, [new InsertByteMutator()]);
        dispatcher.StartSequence(null);
        Assert.Equal(4, dispatcher.Mutate(new byte[4], 4, 4));
    }

    [Fact]
    public void Dispatcher_SizeChange_InvalidatesReadLog()
    {
        var context = CreateContext(0);
        var dispatcher = new MutationDispatcher(context, [new InsertByteMutator()]);
        dispatcher.StartSequence(context.ReadLog);
        Assert.True(context.IsReadLogValid);
        dispatcher.Mutate(new byte[32], 16, 32);
        Assert.False(context.IsReadLogValid);
    }

    [Fact]
    public void Dispatcher_IsDeterministic()
    {
        Assert.Equal(Run(), Run());

        static string Run()
        {
            var context = CreateContext(1234);
            var dispatcher = new MutationDispatcher(context);
            var data = new byte[128];
            var size = 16;
            var results = new List<string>();
            for (var i = 0; i < 200; i++)
            {
                dispatcher.StartSequence(null);
                size = dispatcher.Mutate(data, size, 128);
                results.Add(dispatcher.FormatSequence() + ":" + Convert.ToHexString(data, 0, size));
            }

            return string.Join('\n', results);
        }
    }
}
