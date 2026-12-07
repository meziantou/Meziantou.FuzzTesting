using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Meziantou.FuzzTesting.Metadata.Tests;

/// <summary>An assembly compiled by the tests with the constructs the rewriter must handle.</summary>
internal static class CompiledSample
{
    public const string ExternalPdbName = "CompiledSample (external PDB)";
    public const string EmbeddedPdbName = "CompiledSample (embedded PDB)";
    public const string ThrowLineMarker = "// THROW LINE";

    public static readonly Lazy<string> ExternalPdb = new(() => Compile("CompiledSampleExternal", DebugInformationFormat.PortablePdb));
    public static readonly Lazy<string> EmbeddedPdb = new(() => Compile("CompiledSampleEmbedded", DebugInformationFormat.Embedded));

    /// <summary>1-based line of <see cref="ThrowLineMarker"/> in the source.</summary>
    public static int ThrowLine => Source.Split('\n').Select((line, index) => (line, index)).Single(item => item.line.Contains(ThrowLineMarker, StringComparison.Ordinal)).index + 1;

    public static string[] EntryPoints { get; } = ["Branches", "Loops", "Switch", "Exceptions", "Filters", "Async", "Iterator", "Lambdas", "Strings", "StaticData", "Stackalloc", "FunctionPointer", "Generics", "Structs", "LongMethod", "Resources", "Events", "Varargs", "NativeCall"];

    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices;
        using System.Text;
        using System.Threading.Tasks;

        [assembly: System.Reflection.AssemblyVersion("1.2.3.4")]

        namespace CompiledSample
        {
            public enum Color : byte { Red = 1, Green = 2, Blue = 4 }

            [Flags]
            public enum Big : ulong { None = 0, Max = ulong.MaxValue }

            [StructLayout(LayoutKind.Explicit, Size = 16)]
            public struct Explicit
            {
                [FieldOffset(0)] public long A;
                [FieldOffset(4)] public int B;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public unsafe struct Packed
            {
                public byte X;
                public fixed int Buffer[4];
            }

            public interface IShape
            {
                double Area { get; }
                string Describe() => "shape:" + Area.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            public sealed class Square(double side) : IShape
            {
                public double Area => side * side;
            }

            public sealed class Publisher
            {
                public event EventHandler<int>? Changed;
                public int Value { get; private set; }
                public void Set(int value) { Value = value; Changed?.Invoke(this, value); }
            }

            public static class Native
            {
                [DllImport("kernel32.dll", EntryPoint = "GetTickCount", ExactSpelling = true)]
                public static extern uint GetTickCountWindows();

                [DllImport("libc", EntryPoint = "strlen")]
                public static extern int StrLen([MarshalAs(UnmanagedType.LPStr)] string value);
            }

            public static class Entry
            {
                private static ReadOnlySpan<byte> Bytes => new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 };
                private static readonly int[] Primes = { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37 };
                private static readonly long[] Longs = { 1L, long.MaxValue, long.MinValue, 42L };

                public static string Branches(int value)
                {
                    if (value < 0) return "negative";
                    if (value == 0) return "zero";
                    return value % 2 == 0 ? "even" : "odd";
                }

                public static string Loops(int value)
                {
                    var sum = 0;
                    for (var i = 0; i < Math.Abs(value) % 50; i++)
                    {
                        if (i % 7 == 3) continue;
                        if (i > 40) break;
                        sum += i;
                    }

                    var j = 0;
                    do { j++; } while (j < value % 5);
                    return sum + "/" + j;
                }

                public static string Switch(int value)
                {
                    switch (value % 10)
                    {
                        case 0: return "a";
                        case 1: return "b";
                        case 2: return "c";
                        case 3: return "d";
                        case 5: return "f";
                        case 8: return "i";
                        default: return value switch { < -100 => "very negative", > 1000 => "large", _ => "other" };
                    }
                }

                public static string Exceptions(int value)
                {
                    var log = new StringBuilder();
                    try
                    {
                        try
                        {
                            log.Append("try;");
                            if (value % 3 == 0) throw new InvalidOperationException("three");
                            if (value % 3 == 1) throw new ArgumentException("one");
                            log.Append("no throw;");
                        }
                        catch (InvalidOperationException ex)
                        {
                            log.Append("catch ").Append(ex.Message).Append(';');
                        }
                        finally
                        {
                            log.Append("finally;");
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Append("outer ").Append(ex.GetType().Name).Append(';');
                    }

                    using (var stream = new MemoryStream())
                    {
                        stream.WriteByte((byte)value);
                        log.Append(stream.Length);
                    }

                    return log.ToString();
                }

                public static string Filters(int value)
                {
                    try
                    {
                        if (value % 2 == 0) throw new ArgumentOutOfRangeException(nameof(value), value, "even");
                        throw new FormatException("odd");
                    }
                    catch (ArgumentOutOfRangeException ex) when (ex.ActualValue is int v && v > 10)
                    {
                        return "large even";
                    }
                    catch (Exception ex) when (Log(ex))
                    {
                        return "never";
                    }
                    catch (Exception ex)
                    {
                        return "other " + ex.GetType().Name;
                    }
                }

                private static bool Log(Exception ex) => ex.Message.Length < 0;

                public static string Async(int value) => AsyncCore(value).GetAwaiter().GetResult();

                private static async Task<string> AsyncCore(int value)
                {
                    var result = 0;
                    for (var i = 0; i < Math.Abs(value) % 4; i++)
                    {
                        await Task.Yield();
                        try
                        {
                            result += await Compute(i);
                            if (i == 2 && value < 0) throw new InvalidOperationException();
                        }
                        catch (InvalidOperationException)
                        {
                            result -= 100;
                        }
                    }

                    return result.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                private static async ValueTask<int> Compute(int i)
                {
                    await Task.Delay(0);
                    return i * 10;
                }

                public static string Iterator(int value) => string.Join(",", Sequence(value).Take(10));

                private static IEnumerable<int> Sequence(int value)
                {
                    try
                    {
                        for (var i = 0; ; i++)
                        {
                            if (i > Math.Abs(value) % 8) yield break;
                            yield return i * value;
                        }
                    }
                    finally
                    {
                        Console.Write("");
                    }
                }

                public static string Lambdas(int value)
                {
                    var captured = value * 2;
                    Func<int, int> add = x => x + captured;
                    int Local(int y) => y * captured + value;
                    var list = Enumerable.Range(0, 5).Select(add).Where(x => x % 2 == 0).Select(Local).ToList();
                    return string.Join(",", list);
                }

                public static string Strings(int value)
                {
                    var s = "emoji 😀 / null \0 / surrogate \uD800 / tab \t / " + value;
                    return s.Length + ":" + s.Replace("\0", "NUL", StringComparison.Ordinal) + "|" + "" + "|" + "😀😀".Length;
                }

                public static string StaticData(int value)
                {
                    var index = Math.Abs(value) % Bytes.Length;
                    return Bytes[index] + "/" + Primes[Math.Abs(value) % Primes.Length] + "/" + Longs[Math.Abs(value) % Longs.Length] + "/" + "abc"u8.Length;
                }

                public static unsafe string Stackalloc(int value)
                {
                    var length = 1 + (Math.Abs(value) % 32);
                    byte* buffer = stackalloc byte[length];
                    for (var i = 0; i < length; i++) buffer[i] = (byte)(i * 3);
                    var sum = 0;
                    for (var i = 0; i < length; i++) sum += buffer[i];
                    Span<int> span = stackalloc int[] { 1, 2, 3, value };
                    return sum + "/" + span[3];
                }

                private static int Twice(int x) => x * 2;

                public static unsafe string FunctionPointer(int value)
                {
                    delegate*<int, int> pointer = &Twice;
                    return pointer(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                public static string Generics(int value)
                {
                    var box = new Box<int>(value);
                    var pair = Pair.Create(box, "x");
                    return Describe(pair.Item1.Value) + Describe("s") + Describe(Color.Blue) + Max(value, 3) + pair.Item2;
                }

                private static string Describe<T>(T item) => typeof(T).Name + "=" + item;

                private static T Max<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) >= 0 ? a : b;

                public static string Structs(int value)
                {
                    var e = new Explicit { A = value };
                    e.B = 1;
                    var p = new Packed { X = (byte)value };
                    unsafe { p.Buffer[2] = value; }
                    IShape shape = new Square(value);
                    return e.A + "/" + Unsafe.SizeOf<Explicit>() + "/" + Unsafe.SizeOf<Packed>() + "/" + shape.Describe() + "/" + (Big.Max == (Big)ulong.MaxValue);
                }

                public static string Resources(int value)
                {
                    using var stream = typeof(Entry).Assembly.GetManifestResourceStream("Sample.Resource.txt");
                    using var reader = new StreamReader(stream!);
                    return reader.ReadToEnd() + value;
                }

                public static string Events(int value)
                {
                    var publisher = new Publisher();
                    var total = 0;
                    publisher.Changed += (_, v) => total += v;
                    publisher.Set(value);
                    publisher.Set(1);
                    return total + "/" + publisher.Value;
                }

                public static string Varargs(int value) => Sum(__arglist(value, 2, 3)).ToString(System.Globalization.CultureInfo.InvariantCulture);

                private static int Sum(__arglist)
                {
                    var iterator = new ArgIterator(__arglist);
                    var total = 0;
                    while (iterator.GetRemainingCount() > 0) total += __refvalue(iterator.GetNextArg(), int);
                    return total;
                }

                public static string NativeCall(int value) => OperatingSystem.IsWindows() ? (Native.GetTickCountWindows() > 0).ToString() : (Native.StrLen("abc") + value).ToString(System.Globalization.CultureInfo.InvariantCulture);

                public static string LongMethod(int value)
                {
                    var x = value;
                    if (x > 0)
                    {
                        x = (x * 31) + 7; x ^= x >> 3; x = (x * 17) + 1; x ^= x << 5; x = (x * 13) + 3; x ^= x >> 7;
                        x = (x * 31) + 7; x ^= x >> 3; x = (x * 17) + 1; x ^= x << 5; x = (x * 13) + 3; x ^= x >> 7;
                    }

                    for (var i = 0; i < 3; i++)
                    {
                        x += i;
                        x = (x * 31) + 7; x ^= x >> 3; x = (x * 17) + 1; x ^= x << 5; x = (x * 13) + 3; x ^= x >> 7;
                    }

                    return x.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                public static void Throw(int value)
                {
                    var message = "boom " + value;
                    throw new InvalidOperationException(message); // THROW LINE
                }
            }

            public sealed class Box<T>(T value)
            {
                public T Value { get; } = value;
            }

            public static class Pair
            {
                public static (T1 Item1, T2 Item2) Create<T1, T2>(T1 a, T2 b) => (a, b);
            }
        }
        """;

    private static string Compile(string assemblyName, DebugInformationFormat format)
    {
        var directory = TestEnvironment.CreateTempDirectory(assemblyName);
        var syntaxTree = CSharpSyntaxTree.ParseText(Source, new CSharpParseOptions(LanguageVersion.Latest), path: Path.Combine(directory, "Sample.cs"), encoding: System.Text.Encoding.UTF8);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug, allowUnsafe: true, deterministic: true, nullableContextOptions: NullableContextOptions.Enable));

        var dllPath = Path.Combine(directory, assemblyName + ".dll");
        var pdbPath = Path.ChangeExtension(dllPath, ".pdb");
        using var win32Resources = compilation.CreateDefaultWin32Resources(versionResource: true, noManifest: false, manifestContents: null, iconInIcoFormat: null);
        using var peStream = File.Create(dllPath);
        using var pdbStream = format == DebugInformationFormat.PortablePdb ? File.Create(pdbPath) : null;
        var result = compilation.Emit(
            peStream,
            pdbStream,
            win32Resources: win32Resources,
            manifestResources: [new ResourceDescription("Sample.Resource.txt", () => new MemoryStream("Hello from a resource"u8.ToArray()), isPublic: true)],
            options: new EmitOptions(debugInformationFormat: format, pdbFilePath: pdbPath),
            embeddedTexts: format == DebugInformationFormat.Embedded ? [EmbeddedText.FromSource(syntaxTree.FilePath, syntaxTree.GetText())] : null);

        if (!result.Success)
            throw new InvalidOperationException("Compilation failed: " + string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        return dllPath;
    }

    /// <summary>Calls every entry point on a few inputs and returns the results (or exception types).</summary>
    public static List<string> Run(System.Reflection.Assembly assembly)
    {
        var entry = assembly.GetType("CompiledSample.Entry", throwOnError: true)!;
        var results = new List<string>();
        foreach (var name in EntryPoints)
        {
            var method = entry.GetMethod(name) ?? throw new InvalidOperationException(name);
            foreach (var input in new[] { -101, -7, -1, 0, 1, 2, 3, 4, 5, 8, 11, 12, 1001 })
            {
                results.Add($"{name}({input}) = {Invoke(() => method.Invoke(null, [input]))}");
            }
        }

        return results;
    }

    public static string Invoke(Func<object?> action)
    {
        try
        {
            return "ok " + action();
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
        {
            return "throws " + ex.InnerException.GetType().FullName + ": " + ex.InnerException.Message;
        }
    }

    public static ImmutableArray<string> Names => [ExternalPdbName, EmbeddedPdbName];
}
