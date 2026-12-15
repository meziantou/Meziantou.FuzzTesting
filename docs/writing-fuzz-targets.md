# Writing fuzz targets

A fuzz target is a `static` method with the `[FuzzTarget]` attribute. The fuzzer calls it with inputs it generates, again and again, looking for inputs that make it crash. The project containing the targets references the `Meziantou.FuzzTesting.Abstractions` package.

```csharp
using Meziantou.FuzzTesting;

public static class JsonFuzzTargets
{
    [FuzzTarget]
    public static void Parse(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            // Invalid JSON is expected
        }
    }
}
```

A target crashes when it throws an exception (other than the ignored ones), overflows the stack, uses too much memory, takes too long, or kills the process. Anything else is a successful execution. Use exceptions or `Trace.Assert` (`Debug.Assert` is removed from Release builds) to turn wrong results into crashes, for example a round-trip check:

```csharp
[FuzzTarget]
public static void RoundTrip(int[] values)
{
    var copy = MySerializer.Deserialize(MySerializer.Serialize(values));
    if (!copy.SequenceEqual(values))
        throw new InvalidOperationException("Round-trip failed");
}
```

A failed assertion (`Trace.Assert`, or `Debug.Assert` in an assembly built with the `DEBUG` constant) throws a `DebugAssertException`. The first one of each execution is reported as the crash when the target ends, even when the code under test catches the exception, or then throws another one. This includes the assertions of the tasks and threads the execution starts, if they fail before the target returns; wait for them in the target.

## The method

- It must be `static` and not generic. It can be in any class, public or not.
- It returns `void`, `Task`, `ValueTask` or `Task<T>`/`ValueTask<T>` (async targets are awaited).
- It should be deterministic: the same input must take the same path, so that crashes can be reproduced and coverage makes sense. Avoid randomness, the current time, and state kept between executions (static caches are fine if they don't change the behavior).
- It should be fast: thousands of executions per second find more bugs than a few.

## The attribute

| Property | Description |
| --- | --- |
| `Name` (constructor) | Name of the target, used by `--target`. Default: the method name. |
| `MaxLength` | Maximum input length in bytes. Default: 4096. |
| `IgnoredExceptions` | Exception types (and derived types) that are not crashes, e.g. `[typeof(FormatException)]`. |
| `TimeoutMs` | Maximum duration of one execution. Default: 10 seconds. |
| `MemoryLimitMB` | Memory limit of the process running the target. Default: 2048. 0: no limit. |
| `MallocLimitMB` | Maximum memory allocated by one execution. Default: the memory limit. |
| `StackSizeKB` | Stack size of the thread running the target. Default: 1024. A smaller stack finds deep recursions faster. |

The command-line options (`--timeout`, `--memory-limit`, `--malloc-limit`, `--stack-size`, `--max-len`) override these values.

## Parameters

The fuzzer generates bytes. The parameters of the target are decoded from these bytes, in order. You can use typed parameters, a `FuzzInput` to read the values yourself, or both.

### Typed parameters

| Type | Decoding |
| --- | --- |
| `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `nint`, `nuint`, `Int128`, `UInt128`, `char` | Little-endian bytes |
| `Half`, `float`, `double` | Bits of the value (any value, including NaN and infinities) |
| `decimal`, `Guid`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `DateOnly`, `TimeOnly` | Always a valid value |
| Enums | One of the defined values. For a `[Flags]` enum, a combination (bitwise OR) of the defined values (see below) |
| `string` | UTF-8, invalid bytes become U+FFFD unless the parameter has `[LosslessStrings]` (see [Lossless strings](#lossless-strings)). The last parameter takes the rest of the input; the others are variable-length (see below) |
| `byte[]`, `ReadOnlyMemory<byte>`, `Memory<byte>` | Same as `string` |
| `ReadOnlySpan<byte>`, `Span<byte>` | Only as the last parameter: the rest of the input |
| `T?` (nullable value types) | A `bool`, then the value if it's `true` |
| `T[]`, `List<T>`, `IList<T>`, `ICollection<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>` | Items of a supported type. The last parameter takes items until the end of the input; the others start with a length (0-255) |

The decoding never fails: when the input is too short, the missing bytes are zeros, strings and arrays are empty.

An enum is read as an index into its distinct defined values. An enum with `[Flags]` is read as a bit mask with one bit per distinct non-zero defined value (the single-bit values first, then the combinations the enum defines), and the value is the bitwise OR of the selected values: for `[Flags] enum GlobOptions { None = 0, IgnoreCase = 1, MatchLeadingDot = 2 }`, the fuzzer generates `None`, `IgnoreCase`, `MatchLeadingDot` and `IgnoreCase | MatchLeadingDot`, never an undefined bit. Both use as few bytes as the number of values needs (one byte up to 8 flags). The fuzzer knows these fields, and mutates a flags enum by toggling one flag. Before flag combinations were supported, a `[Flags]` enum was read as an index like other enums, so inputs saved by an older version (corpus, crashes, seeds) may decode to a different value of this parameter.

A variable-length value (`string` or `byte[]` that is not the last parameter, or `FuzzInput.ReadString`) ends at a `\` followed by a byte other than `\`; `\\` is an escaped `\`. This keeps the next values aligned when the fuzzer inserts or removes bytes.

For other types, implement `IFuzzValueProvider<T>` and register it with `[FuzzValueProvider(typeof(MyProvider))]` on a parameter, on the type it creates, or on the assembly (in this order of precedence):

```csharp
public sealed class PointProvider : IFuzzValueProvider<Point>
{
    public Point Read(FuzzInput input) => new(input.ReadInt32InRange(-100, 100), input.ReadInt32InRange(-100, 100));
}

[assembly: FuzzValueProvider(typeof(PointProvider))]

[FuzzTarget]
public static void Distance(Point a, Point b) => Geometry.Distance(a, b);
```

### Lossless strings

A .NET string can hold any sequence of UTF-16 code units, including unpaired surrogates, which some code handles wrong. The default decoding of the strings never creates one: every invalid UTF-8 sequence becomes U+FFFD. `[LosslessStrings]` on a `string` parameter (or a collection of strings) changes the decoding, not the bytes the parameter reads:

| Bytes | Characters |
| --- | --- |
| Valid UTF-8 | As usual |
| A surrogate encoded as three bytes (`ED A0..BF 80..BF`, as in WTF-8) | This surrogate |
| Any other invalid byte `b` | One character, `U+DC00 \| b` (an unpaired low surrogate) |

```csharp
[FuzzTarget]
public static void Parse(ParserOptions options, [LosslessStrings] string text) => MyParser.Parse(text, options);
```

- `[assembly: LosslessStrings]` applies to the parameters of all the targets of the assembly. `[LosslessStrings(false)]` on a parameter restores the default decoding.
- The reads of `FuzzInput` don't depend on the attribute, give them the encoding: `input.ReadRemainingString(LosslessUtf8Encoding.Instance)`, `input.ReadString(encoding: LosslessUtf8Encoding.Instance)`.
- `LosslessUtf8Encoding.Instance.GetBytes(text)` writes a seed for a text with unpaired surrogates; `GetString(bytes)` decodes it.
- The fuzzer encodes the unpaired surrogates of the string literals and of the operands of the string comparisons the same way, so a comparison with `"\uD800"` can be solved, and inserts unpaired surrogates in the lossless strings (see `Unicode` in [How it works](how-it-works.md#mutations)). Code that handles text from callers it doesn't trust should be fuzzed with `[assembly: LosslessStrings]`.

### FuzzInput

`FuzzInput` reads values from the input, from the start. It must be the last parameter, and there can be only one (the other parameters are read first). Reading past the end never throws: it returns zeros and empty values.

| Method | Description |
| --- | --- |
| `ReadBoolean`, `ReadByte`, `ReadInt32`, `ReadUInt64`, `ReadDouble`, `ReadDecimal`, `ReadGuid`, `ReadDateTime`… | One value of the type |
| `ReadInt32InRange(min, max)`, `ReadInt64InRange(min, max)` | An integer in `[min, max]` |
| `ReadEnum<T>()` | One of the defined values of `T`, or a combination of them for a `[Flags]` enum |
| `PickOne(items)` | One item of a list |
| `ReadLength(max)` | A length in `[0, max]`, e.g. a number of items |
| `ReadBytes(count)`, `ReadBytesAsSpan(count)` | A fixed number of bytes |
| `ReadVariableLengthBytes(maxLength)`, `ReadString(maxLength, encoding)` | A variable-length value (see above) |
| `ReadRemainingBytes()`, `ReadRemainingBytesAsSpan()`, `ReadRemainingString(encoding)` | The rest of the input |
| `IsEmpty`, `RemainingBytes`, `Position`, `Length`, `Data` | The state of the input |

```csharp
[FuzzTarget]
public static void Commands(FuzzInput input)
{
    var stack = new MyStack<int>();
    while (!input.IsEmpty)
    {
        switch (input.ReadEnum<Command>())
        {
            case Command.Push: stack.Push(input.ReadInt32()); break;
            case Command.Pop: if (stack.Count > 0) stack.Pop(); break;
            case Command.Clear: stack.Clear(); break;
        }

        Validate(stack);
    }
}
```

The fuzzer records the values read by the target (their offset, size and type). The mutations use it to change a value as a whole (an integer as an integer, a string as a string), and the solver uses it to find the bytes to change to make a comparison go the other way.

## Seeds and dictionaries

Fuzzing starts from seed inputs. Valid inputs (e.g. sample files of a file format) help a lot: the fuzzer doesn't have to discover the structure first. The seeds are:

- the files of `Corpus/<Type.Method>/` and `Regressions/<Type.Method>/` in the project (see [Project layout](cli.md#project-layout));
- the seeds of the target defined in code: the `[FuzzSeed]` values, and the inputs computed by the members of `[FuzzSeedSource]`;
- the files of the `--seeds` directories;
- the working corpus of the previous runs (`.fuzz/<Type.Method>/corpus`).

`Type` is the simple name of the type, without the namespace. `dotnet fuzz run` prints each seed directory with its number of inputs, or `not found`, and warns about the subfolders of `Corpus/` and `Regressions/` that match no target (e.g. named with the namespace): check these lines when the seeds seem ignored. A seed of `Regressions/` that still crashes is reported as a known crash and doesn't stop the run (see [Crashes](cli.md#crashes)).

```csharp
[FuzzTarget]
[FuzzSeed("""{"name":"value","items":[1,2,3]}""")]           // text, encoded as UTF-8
[FuzzSeed(0x7B, 0x7D, Name = "empty object")]                // bytes
public static void Parse(string json) { ... }
```

The seed is the input bytes, so for typed parameters it uses their encoding (see [Typed parameters](#typed-parameters)): a text seed fits a target with a single `string` parameter.

### Computed seeds

When the seeds are computed by code or shared by several targets, name the member that returns them with `[FuzzSeedSource]`:

```csharp
[FuzzTarget("csv-reader", MaxLength = 8 * 1024)]
[FuzzSeedSource(nameof(GetReaderSeeds))]
[FuzzDictionary(nameof(Tokens))]
private static void Reader(byte dialect, byte chunks, string text) => CsvReader.Read(text, dialect, chunks);

private static IEnumerable<(string Name, byte[] Data)> GetReaderSeeds()
{
    foreach (var (name, text) in CsvSamples.All)
        yield return (name, [0, 1, .. Encoding.UTF8.GetBytes(text)]);
}

private static readonly string[] Tokens = ["\"", ",", "\r\n"];
```

- The member is a static method without parameters, property or field, of any accessibility, of the type of the target or of another one: `[FuzzSeedSource(nameof(CsvSamples.Seeds), MemberType = typeof(CsvSamples))]`. Several attributes combine several members.
- It returns a collection (`IEnumerable<T>`, an array, a list...) of `byte[]`, `ReadOnlyMemory<byte>` or `string`, or of pairs with the name of each input: `(string Name, byte[] Data)`, `(string Name, ReadOnlyMemory<byte> Data)`, `(string Name, string Text)`. A text is encoded as UTF-8, unpaired surrogates included (see [Lossless strings](#lossless-strings)).
- The name is shown when the input fails, by the fuzzer and by the [unit tests](#running-the-inputs-as-unit-tests): `GetReaderSeeds[3] quoted`.
- The code of the member runs when the target is loaded, to fuzz it or to run inputs (`dotnet fuzz run`, `repro`...), not when the targets are listed. It runs in each process that loads the target: it should be fast, and return the same inputs every time.
- A member that doesn't exist, isn't static or doesn't have one of these types is an error, that `dotnet fuzz list` shows too. So is a member that throws, when the target is loaded.

The analyzers may report a private target as unused (IDE0051): make it `internal`, or disable the rule for the file.

### Dictionaries

A dictionary lists keywords of the format: the fuzzer inserts them into the inputs. `[FuzzDictionary]` names a member that returns them, with the same rules as `[FuzzSeedSource]`, without names. Several targets can share a member, a target can have several attributes, and the duplicates are ignored. Use `byte[]` for the tokens of a binary format: in a `string`, a character above U+007F is several bytes.

`--dict` adds the tokens of a file, in the AFL/libFuzzer format:

```
# JSON
true="true"
null="null"
"\\"
"\x00\x01"
```

The tokens longer than 128 bytes are ignored. Comparisons are instrumented, so the constants the target compares with (`== "admin"`, `switch`, `StartsWith`) are found without a dictionary in most cases.

## Targets defined at run time

An advanced option, for the targets that are generated: prefer a `[FuzzTarget]` method when you write the targets by hand. It has typed parameters and custom mutators, and [`[FuzzSeedSource]`](#computed-seeds) and [`[FuzzDictionary]`](#dictionaries) compute its seeds and dictionary.

A project that keeps its targets in a list (for instance to also run them with libFuzzer, through one entry point that selects the target by name) doesn't need a `[FuzzTarget]` method per target: a static property or method marked with `[FuzzTargetProvider]` returns them as `FuzzTargetDefinition`s, each with a name, the code to run (it gets the whole input as a `ReadOnlySpan<byte>`), and optionally seeds, dictionary tokens and the settings of `[FuzzTarget]`:

```csharp
public static class ParserFuzzTargets
{
    [FuzzTargetProvider]
    public static IEnumerable<FuzzTargetDefinition> Targets => MyFuzzTargets.All.Select(target => new FuzzTargetDefinition(target.Name, data => target.Run(data))
    {
        Seeds = target.GetSeeds().Select(seed => seed.Data),
        Dictionary = target.Tokens.Select(Encoding.UTF8.GetBytes),
        IgnoredExceptions = [typeof(FormatException)],
    });
}
```

- `dotnet fuzz list` shows them with the others, as `Namespace.ParserFuzzTargets.<name>(ReadOnlySpan<byte>)`, and `--target` selects one by its name (`csv-reader`), `ParserFuzzTargets.csv-reader` or the full name. Their folders are `Corpus/ParserFuzzTargets.<name>/`, `Regressions/…` and `.fuzz/…`, so the name can't contain a dot nor a character that can't be in the name of a folder (`\ / : * ? " < > |`), and two targets of a type can't have the same name.
- The provider runs each time the targets are listed or one of them is loaded: it should be fast and return the same targets every time. The seeds are enumerated only when the target is fuzzed. A provider that isn't a static member returning `IEnumerable<FuzzTargetDefinition>`, or that throws, is an error.
- The seeds are loaded like the `[FuzzSeed]` values, and the tokens of `Dictionary` are added to those of `--dict`.
- They don't have typed parameters nor custom mutators.
- `FuzzRegressionTheory` runs their regressions, their corpus and their seeds (see [Running the inputs as unit tests](#running-the-inputs-as-unit-tests)).
## Custom mutators

The built-in mutations change bytes, and the comparison feedback and the solver fix the values the target compares, including a checksum stored in the input and compared with the one the target computes (input-to-state replaces it). Some formats defeat them: a signature or a checksum that is not compared as such (e.g. used as a key), a compressed or encrypted payload, a grammar where almost every random change is a syntax error. A custom mutator knows the format and produces valid inputs, like libFuzzer's `LLVMFuzzerCustomMutator`. Implement `IFuzzMutator` and register it with `[FuzzMutator]`:

```csharp
[FuzzTarget(MaxLength = 1024)]
[FuzzMutator(typeof(SignedMessageMutator))]
public static void ReadMessage(ReadOnlySpan<byte> data) => MessageReader.Read(data);

// The input is a payload followed by its CRC-32 (Crc32 from System.IO.Hashing): mutate the payload, then write the CRC of the result
public sealed class SignedMessageMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        var payloadSize = Math.Max(0, Math.Min(size, maxSize) - 4);
        if (payloadSize > 0)
            data[random.Next(payloadSize)] = (byte)random.Next(256);

        BinaryPrimitives.WriteUInt32LittleEndian(data[payloadSize..], Crc32.HashToUInt32(data[..payloadSize]));
        return payloadSize + 4;
    }

    // Optional, like LLVMFuzzerCustomCrossOver: combine two inputs of the corpus. Return -1 to let the fuzzer do it.
    public int CrossOver(ReadOnlySpan<byte> data1, ReadOnlySpan<byte> data2, Span<byte> output, Random random) => -1;
}
```

- `Mutate` changes `data[..size]` in place and returns the new size. `data` has room for `maxSize` bytes; the size must be between 0 and `maxSize`. The input is the raw bytes: for typed parameters, it uses their encoding (see [Typed parameters](#typed-parameters)). A target with a single `string` parameter gets the whole input as UTF-8.
- The fuzzer alternates the custom mutations with its own: `Probability` (default 0.5) is the fraction of the mutations done by the mutator; with `Probability = 1`, only the mutator changes the inputs. The built-in mutations still explore what the mutator doesn't know, so the mutator can focus on keeping the input valid. When it can't parse an input (e.g. one changed by a built-in mutation), it can return it unchanged or create a valid one.
- Use the `Random` given to the methods for every random choice: `--seed` then reproduces the run.
- Put the attribute on the class to use the mutator for all its targets. The mutator needs a public parameterless constructor. It runs in the agent process, next to the target, and the mutation and the execution are a single round trip: a custom mutation costs no more than a built-in one.
- If the mutator throws, returns an invalid size, or kills the process, fuzzing stops with an error (exit code 2): this is a bug in the mutator, not in the code under test. A crash of the target saves the mutated input, as usual.
- `dotnet fuzz list` shows the mutator of each target, and the status lines show `Custom` and `CustomCrossOver` in the mutations (`MS:`) of the inputs they found.

## Running the inputs as unit tests

Once a crash is fixed, keep its input as a regression test: `dotnet fuzz promote` copies it to `Regressions/<Type.Method>/`. The `Meziantou.FuzzTesting.Xunit` package runs these inputs, the files of `Corpus/<Type.Method>/` and the seeds defined in code (`[FuzzSeed]`, `[FuzzSeedSource]`) as test cases (xUnit v3), without the fuzzer and without instrumentation:

```csharp
using Meziantou.FuzzTesting.Xunit;

public class JsonFuzzTests
{
    [FuzzRegressionTheory(typeof(JsonFuzzTargets), nameof(JsonFuzzTargets.Parse))]
    public void Regressions(FuzzRegressionCase c) => c.Run();
}
```

- Each input is one test case, named `Parse/exception-1ad427114a7b521f`, `Parse/Corpus/sample.json`, `Parse/[FuzzSeed] empty object` or `Parse/GetSeeds[3] quoted` (`[FuzzSeedSource]`).
- `Run` calls the target with the input, and fails with a `FuzzRegressionException` when it crashes. The `IgnoredExceptions` of the target are not failures. A failed assertion is one even when the code under test catches its exception, as in the fuzzer.
- An input longer than the `MaxLength` of the target (4096 bytes by default) fails too: the fuzzer truncates it, so it doesn't start from this input. Increase `MaxLength`, or set `CheckMaxLength = false` on the attribute.
- Inputs whose crash kills the process (`stackoverflow-…`, `oom-…`, `failfast-…`) or is detected by the agent (`timeout-…`, `large-alloc-…`) run in an agent process, with the limits of the target: a stack overflow fails its test case instead of crashing the test host. The other inputs run in the test process, so you can debug them.
- The package copies `Regressions/` and `Corpus/` of the test project to its output. The targets can be in the test project or in a project it references, but the folders are those of the test project: run `dotnet fuzz` with `--project` set to the test project, or set the MSBuild properties below to share them.

| MSBuild property | Package | Description |
| --- | --- | --- |
| `FuzzRegressionsDirectory` | `Meziantou.FuzzTesting.Abstractions` | The directory of the regressions, relative to the project. Default: `Regressions`. Its files are removed from the items of the project (not compiled, embedded or copied). With `Meziantou.FuzzTesting.Xunit`, it is copied to `Regressions/` of the output. |
| `FuzzCorpusDirectory` | `Meziantou.FuzzTesting.Abstractions` | The directory of the seed inputs, relative to the project. Default: `Corpus`. Its files are removed from the items of the project (not compiled, embedded or copied). With `Meziantou.FuzzTesting.Xunit`, it is copied to `Corpus/` of the output. |
| `FuzzCopyInputsToOutput` | `Meziantou.FuzzTesting.Xunit` | Copy the inputs to the output. Default: `true`. |

Without the name of a method, the attribute covers all the targets of the type, private methods included:

```csharp
public class CsvFuzzTests
{
    [FuzzRegressionTheory(typeof(CsvFuzzTargets), OneCasePerTarget = true)]
    public void Regressions(FuzzRegressionCase c) => c.Run();
}
```

By default, each input is a test case, so the seeds of all the targets are computed when the tests are discovered. With `OneCasePerTarget = true`, each target is a test case, which computes the seeds when it runs, runs all the inputs, and reports all the ones that fail: use it for the targets with many seeds. The test case of a target without inputs is skipped.

For the [targets defined at run time](#targets-defined-at-run-time), the name is the one of the provider, to cover all its targets, or the one of a target: `[FuzzRegressionTheory(typeof(ParserFuzzTargets), nameof(ParserFuzzTargets.Targets))]`. Their seeds are named `json-parse/Seeds[3] {"a":1}`.

The attribute has the matching properties (`RegressionsDirectory`, `CorpusDirectory`, relative to the output), plus `IncludeCorpus`, `IncludeSeeds`, `OneCasePerTarget`, `CheckMaxLength` and `OutOfProcess` (run every input in an agent process).

Outside of xUnit, `dotnet fuzz repro --target Parse --dir Regressions/Parse` runs the regressions, and its exit code is 1 when one of them crashes.

## What is instrumented

By default, only your code is instrumented: the fuzzing project and the projects it references, plus the assemblies referenced by path (`<Reference Include="..." />`). They are found in the `.deps.json` file of the target. NuGet packages are not instrumented: coverage of unrelated libraries makes the corpus bigger without finding more bugs in your code. When the target has no `.deps.json` file, every assembly of its folder is instrumented except the framework, the test frameworks and the fuzzing assemblies.

`--include` and `--exclude` take globs on the assembly name:

- `--include` instruments more assemblies, in addition to your code. Use it for a dependency whose code takes part in parsing the input: `--include Newtonsoft.Json`.
- Framework assemblies (`System.*`, `Microsoft.*`) and test frameworks (`xunit*`) are instrumented only when the pattern names them explicitly: `--include System.Text.Json` or `--include Microsoft.Extensions.*` work, `--include *` doesn't instrument them. An assembly of the shared framework that the pattern names is instrumented from the runtime the target runs on, and loaded instead of the one of the runtime (see [Framework assemblies](how-it-works.md#framework-assemblies)): `--include System.Text.Json` instruments the JSON reader, so the fuzzer can build a document without a seed. The fuzzing assemblies, `System.Private.*` and `System.Runtime` are never instrumented.
- `--exclude` wins over everything else: `--exclude MyApp.Cli` skips a project that doesn't handle the input.

The log of `dotnet fuzz run` lists the instrumented assemblies and how many package assemblies were left out.

## Libraries for native AOT

A library used by native AOT applications runs differently there: dynamic code isn't supported, so it takes other code paths (`RuntimeFeature.IsDynamicCodeSupported` is `false`, regular expressions are interpreted rather than compiled, `System.Text.Json` doesn't use reflection by default...). To fuzz these paths, add `PublishAot` to the fuzzing project:

```xml
<PropertyGroup>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

The SDK writes the feature switches of native AOT into the `runtimeconfig.json` file of the project (the package of the attributes makes it write one for a class library too), and the agent runs the target with them, on the JIT: the instrumentation, the comparison hooks and concolic execution work as usual. Set only some of the switches instead (`<DynamicCodeSupport>false</DynamicCodeSupport>`, `<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>`, `<InvariantGlobalization>true</InvariantGlobalization>`...) to choose them one by one.

The target isn't compiled to native code: the failures that only the AOT compiler or the trimmer cause (a member removed by trimming, a generic instantiation that wasn't compiled ahead of time) are not reproduced. The trim and AOT analyzers (`<IsAotCompatible>true</IsAotCompatible>` on the library) report most of them at build time. With `--in-process`, the target runs with the runtime options of the fuzzer, not those of the project: run it out of process (the default).

## Tips

- One target per entry point, with a narrow scope, finds bugs faster than a target doing everything.
- Catch the exceptions that are part of the contract (e.g. `FormatException` for invalid input) or list them in `IgnoredExceptions`, so that only unexpected exceptions are reported.
- Keep the fuzzing project in Release configuration (the default of `dotnet fuzz run`).
- Run `dotnet fuzz selftest` once on a new machine or CI image to check that stack overflows, out-of-memory and hangs are detected.
- Check the coverage of the corpus with `dotnet fuzz coverage` to find the code the fuzzer doesn't reach, then add seeds or targets for it.
