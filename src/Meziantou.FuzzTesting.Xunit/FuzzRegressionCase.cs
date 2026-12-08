using System.Globalization;
using System.Reflection;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Xunit.Sdk;

namespace Meziantou.FuzzTesting.Xunit;

/// <summary>An input of a fuzz target, run as a test case by <see cref="FuzzRegressionTheoryAttribute"/>.</summary>
public sealed class FuzzRegressionCase : IXunitSerializable
{
    internal static class Sources
    {
        public const string Regression = "regression";
        public const string Corpus = "corpus";
        public const string Seed = "seed";
    }

    private const BindingFlags AllMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private string _targetType = "";
    private string _targetMethodName = "";
    private string _targetName = "";
    private string _source = "";
    private string? _path;
    private string? _relativePath;
    private int _seedIndex = -1;
    private string? _seedName;
    private bool _outOfProcess;

    /// <summary>Used by xUnit to deserialize the test case.</summary>
    [Obsolete("Used by xUnit only")]
    public FuzzRegressionCase()
    {
    }

    private FuzzRegressionCase(Type targetType, string targetMethodName, string targetName, string source, bool outOfProcess)
    {
        _targetType = targetType.AssemblyQualifiedName!;
        _targetMethodName = targetMethodName;
        _targetName = targetName;
        _source = source;
        _outOfProcess = outOfProcess;
    }

    /// <summary>The path of the input file, or <see langword="null"/> for a <see cref="FuzzSeedAttribute"/> value.</summary>
    public string? FilePath => _path;

    /// <summary>The kind of crash the input produced when it was found, from its file name (e.g. <c>stackoverflow-1ad4…</c>).</summary>
    public CrashKind? CrashKind => _path is not null && FuzzProjectLayout.TryGetCrashKind(_path, out var kind) ? kind : null;

    /// <summary>Whether the input runs in an agent process rather than in the test process.</summary>
    public bool RunsOutOfProcess => _outOfProcess || (CrashKind is { } kind && FuzzProjectLayout.RequiresAgent(kind));

    internal static FuzzRegressionCase ForFile(Type targetType, string targetMethodName, string targetName, string source, string path, string relativePath, bool outOfProcess)
        => new(targetType, targetMethodName, targetName, source, outOfProcess) { _path = path, _relativePath = relativePath };

    internal static FuzzRegressionCase ForSeed(Type targetType, string targetMethodName, string targetName, int index, FuzzSeedAttribute seed, bool outOfProcess)
        => new(targetType, targetMethodName, targetName, Sources.Seed, outOfProcess) { _seedIndex = index, _seedName = GetSeedName(seed) };

    /// <summary>Returns the input.</summary>
    public byte[] GetInput()
    {
        if (_path is not null)
            return File.ReadAllBytes(_path);

        var target = GetTarget();
        if ((uint)_seedIndex >= (uint)target.Seeds.Count)
            throw new InvalidOperationException($"The seed {_seedIndex} of {target.FullName} doesn't exist anymore");

        return target.Seeds[_seedIndex].Data;
    }

    /// <summary>
    /// Runs the target with the input. Throws a <see cref="FuzzRegressionException"/> if the target crashes (an
    /// exception that is not one of <see cref="FuzzTargetAttribute.IgnoredExceptions"/>, a stack overflow...).
    /// </summary>
    public void Run()
    {
        var target = GetTarget();
        var input = GetInput();
        if (RunsOutOfProcess)
        {
            RunInAgent(target, input);
        }
        else
        {
            RunInProcess(target, input);
        }
    }

    private void RunInProcess(FuzzTargetDescriptor target, byte[] input)
    {
        var invoker = FuzzTargetInvoker.Create(target);
        try
        {
            invoker.InvokeAndWait(new FuzzInput(input));
        }
        catch (Exception ex)
        {
            if (target.IsIgnoredException(ex))
                return;

            // Report the stack trace of the target, without the frames of the invoker and of this method
            throw new FuzzRegressionException($"The input {this} crashes {target.FullName}: {ex.GetType().FullName}: {ex.Message}", ex, CrashAnalyzer.RemoveFuzzerFrames(ex.StackTrace));
        }
    }

    private void RunInAgent(FuzzTargetDescriptor target, byte[] input)
    {
        var options = new AgentProcessOptions
        {
            TargetAssemblyPath = target.Method.DeclaringType!.Assembly.Location,
            TargetName = target.FullName,
            MaxInputLength = Math.Max(1024 * 1024, input.Length),
        };

        using var agent = AgentProcess.Start(options);
        var result = agent.Run(input);
        if (!result.IsCrash)
            return;

        var crash = result.Crash!;
        var details = crash.StackTrace;
        if (string.IsNullOrEmpty(details))
        {
            details = crash.Output;
        }

        var description = (crash.ExceptionType + " " + crash.Message).Trim();
        throw new FuzzRegressionException($"The input {this} crashes {target.FullName} ({crash.Kind.ToFileName()}){(description.Length > 0 ? ": " + description : "")}{Environment.NewLine}{details}".TrimEnd());
    }

    internal static FuzzTargetDescriptor FindTarget(Type type, string methodName)
    {
        var methods = type.GetMethods(AllMethods).Where(m => m.Name == methodName && m.IsDefined(typeof(FuzzTargetAttribute))).ToList();
        return methods.Count switch
        {
            1 => FuzzTargetDescriptor.FromMethod(methods[0]),
            0 => throw new FuzzTargetException($"'{type.FullName}.{methodName}' is not a method marked with [FuzzTarget]"),
            _ => throw new FuzzTargetException($"Several methods '{type.FullName}.{methodName}' are marked with [FuzzTarget]"),
        };
    }

    private FuzzTargetDescriptor GetTarget()
    {
        var type = Type.GetType(_targetType, throwOnError: true)!;
        return FindTarget(type, _targetMethodName);
    }

    private static string GetSeedName(FuzzSeedAttribute seed)
    {
        if (seed.Name is not null)
            return seed.Name;

        if (seed.Text is not null)
            return Escape(seed.Text.Length <= 32 ? seed.Text : seed.Text[..32]) + (seed.Text.Length <= 32 ? "" : "…");

        var hex = Convert.ToHexString(seed.Data.AsSpan(0, Math.Min(seed.Data.Length, 16)));
        return seed.Data.Length <= 16 ? hex : hex + "…";
    }

    /// <summary>Escapes the control characters, so the name of the test is a single readable line.</summary>
    private static string Escape(string text)
    {
        if (!text.Any(char.IsControl))
            return text;

        var result = new System.Text.StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            var escaped = c switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                '\0' => "\\0",
                _ when char.IsControl(c) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => null,
            };

            if (escaped is null)
            {
                result.Append(c);
            }
            else
            {
                result.Append(escaped);
            }
        }

        return result.ToString();
    }

    /// <summary>The name of the case: <c>&lt;target&gt;/&lt;file&gt;</c>, <c>&lt;target&gt;/Corpus/&lt;file&gt;</c> or <c>&lt;target&gt;/[FuzzSeed] &lt;value&gt;</c>.</summary>
    public override string ToString() => _source switch
    {
        Sources.Regression => _targetName + "/" + _relativePath,
        Sources.Corpus => _targetName + "/" + FuzzProjectLayout.CorpusFolderName + "/" + _relativePath,
        _ => _targetName + "/[FuzzSeed] " + _seedName,
    };

    void IXunitSerializable.Deserialize(IXunitSerializationInfo info)
    {
        _targetType = info.GetValue<string>("type")!;
        _targetMethodName = info.GetValue<string>("method")!;
        _targetName = info.GetValue<string>("name")!;
        _source = info.GetValue<string>("source")!;
        _path = info.GetValue<string>("path");
        _relativePath = info.GetValue<string>("relativePath");
        _seedIndex = int.Parse(info.GetValue<string>("seed")!, CultureInfo.InvariantCulture);
        _seedName = info.GetValue<string>("seedName");
        _outOfProcess = info.GetValue<bool>("outOfProcess");
    }

    void IXunitSerializable.Serialize(IXunitSerializationInfo info)
    {
        info.AddValue("type", _targetType);
        info.AddValue("method", _targetMethodName);
        info.AddValue("name", _targetName);
        info.AddValue("source", _source);
        info.AddValue("path", _path);
        info.AddValue("relativePath", _relativePath);
        info.AddValue("seed", _seedIndex.ToString(CultureInfo.InvariantCulture));
        info.AddValue("seedName", _seedName);
        info.AddValue("outOfProcess", _outOfProcess);
    }
}
