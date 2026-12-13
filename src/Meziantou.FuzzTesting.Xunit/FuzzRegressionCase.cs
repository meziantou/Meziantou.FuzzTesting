using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using Meziantou.FuzzTesting.Agent;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Engine;
using Xunit.Sdk;

namespace Meziantou.FuzzTesting.Xunit;

/// <summary>
/// An input of a fuzz target, run as a test case by <see cref="FuzzRegressionTheoryAttribute"/>, or all the inputs of a target
/// (<see cref="FuzzRegressionTheoryAttribute.OneCasePerTarget"/>).
/// </summary>
public sealed class FuzzRegressionCase : IXunitSerializable
{
    private static class Sources
    {
        public const string Regression = "regression";
        public const string Corpus = "corpus";
        public const string Seed = "seed";

        /// <summary>All the inputs of the target.</summary>
        public const string Target = "target";
    }

    private const BindingFlags AllMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private const int MaxReportedFailures = 10;

    // The targets of the types with a provider. The provider runs once, and each target enumerates its seeds once, not for each test case.
    private static readonly ConcurrentDictionary<Type, Lazy<IReadOnlyList<FuzzTargetDescriptor>>> ProvidedTargets = [];

    private string _targetType = "";
    private string _targetMethodName = "";
    private string _targetName = "";
    private string _source = "";
    private bool _isProvided;
    private string? _path;
    private string? _relativePath;
    private int _seedIndex = -1;
    private string? _seedName;
    private string? _regressionsDirectory;
    private string? _corpusDirectory;
    private bool _includeSeeds;
    private bool _outOfProcess;
    private bool _checkMaxLength;

    /// <summary>Used by xUnit to deserialize the test case.</summary>
    [Obsolete("Used by xUnit only")]
    public FuzzRegressionCase()
    {
    }

    private FuzzRegressionCase(FuzzTargetDescriptor target, bool outOfProcess, bool checkMaxLength)
    {
        _targetType = target.DeclaringType.AssemblyQualifiedName!;
        _targetMethodName = target.Definition is null ? target.Method.Name : target.Name;
        _targetName = target.Name;
        _isProvided = target.Definition is not null;
        _source = Sources.Target;
        _outOfProcess = outOfProcess;
        _checkMaxLength = checkMaxLength;
    }

    /// <summary>The path of the input file, or <see langword="null"/> for a seed of the target or when the case <see cref="RunsAllInputs"/>.</summary>
    public string? FilePath => _path;

    /// <summary>Whether the case runs all the inputs of the target (<see cref="FuzzRegressionTheoryAttribute.OneCasePerTarget"/>), rather than one.</summary>
    public bool RunsAllInputs => _source == Sources.Target;

    /// <summary>The kind of crash the input produced when it was found, from its file name (e.g. <c>stackoverflow-1ad4…</c>).</summary>
    public CrashKind? CrashKind => _path is not null && FuzzProjectLayout.TryGetCrashKind(_path, out var kind) ? kind : null;

    /// <summary>
    /// Whether the input runs in an agent process rather than in the test process. When the case <see cref="RunsAllInputs"/>,
    /// whether all of them do: the regressions whose crash kills the process always run in an agent process.
    /// </summary>
    public bool RunsOutOfProcess => _outOfProcess || (CrashKind is { } kind && FuzzProjectLayout.RequiresAgent(kind));

    /// <summary>Creates the case that runs all the inputs of a target.</summary>
    /// <param name="target">The target.</param>
    /// <param name="regressionsDirectory">The directory of the regressions, containing a folder per target.</param>
    /// <param name="corpusDirectory">The directory of the seed inputs, or <see langword="null"/> not to run them.</param>
    /// <param name="includeSeeds">Whether to run the seeds the target defines in code.</param>
    /// <param name="outOfProcess">Whether to run all the inputs in an agent process.</param>
    /// <param name="checkMaxLength">Whether an input longer than the maximum length of the target is a failure.</param>
    internal static FuzzRegressionCase ForTarget(FuzzTargetDescriptor target, string regressionsDirectory, string? corpusDirectory, bool includeSeeds, bool outOfProcess, bool checkMaxLength)
        => new(target, outOfProcess, checkMaxLength) { _regressionsDirectory = regressionsDirectory, _corpusDirectory = corpusDirectory, _includeSeeds = includeSeeds };

    /// <summary>Returns the cases of the inputs of a case that <see cref="RunsAllInputs"/>: the regressions, the corpus, then the seeds.</summary>
    internal IEnumerable<FuzzRegressionCase> GetInputCases(FuzzTargetDescriptor target)
    {
        foreach (var (source, directory) in new[] { (Sources.Regression, _regressionsDirectory), (Sources.Corpus, _corpusDirectory) })
        {
            if (directory is null)
                continue;

            // The folder of the target is "Type.Method", like the ones "dotnet fuzz run" and "dotnet fuzz promote" use
            var targetDirectory = Path.Combine(directory, FuzzProjectLayout.GetTargetFolderName(target.FullName));
            foreach (var file in FuzzProjectLayout.EnumerateInputFiles(targetDirectory))
            {
                yield return new(target, _outOfProcess, _checkMaxLength)
                {
                    _source = source,
                    _path = file,
                    _relativePath = Path.GetRelativePath(targetDirectory, file).Replace(Path.DirectorySeparatorChar, '/'),
                };
            }
        }

        if (!_includeSeeds)
            yield break;

        for (var i = 0; i < target.Seeds.Count; i++)
        {
            yield return new(target, _outOfProcess, _checkMaxLength)
            {
                _source = Sources.Seed,
                _seedIndex = i,
                _seedName = GetSeedName(target.Seeds[i], isProvided: target.Definition is not null),
            };
        }
    }

    /// <summary>Returns the input.</summary>
    /// <exception cref="InvalidOperationException">The case <see cref="RunsAllInputs"/>, or the seed doesn't exist anymore.</exception>
    public byte[] GetInput() => GetInput(_path is null ? GetTarget() : null);

    private byte[] GetInput(FuzzTargetDescriptor? target)
    {
        if (RunsAllInputs)
            throw new InvalidOperationException($"The test case {this} runs all the inputs of the target, not one.");

        if (_path is not null)
            return File.ReadAllBytes(_path);

        if ((uint)_seedIndex >= (uint)target!.Seeds.Count)
            throw new InvalidOperationException($"The seed {_seedIndex} of {target.FullName} doesn't exist anymore");

        return target.Seeds[_seedIndex].Data;
    }

    /// <summary>
    /// Runs the target with the input. Throws a <see cref="FuzzRegressionException"/> if the target crashes (an exception
    /// that is not one of <see cref="FuzzTargetAttribute.IgnoredExceptions"/>, a failed assertion even if the code under test
    /// catches its exception, a stack overflow...), or if the input is longer than the maximum length of the target. When the
    /// case <see cref="RunsAllInputs"/>, runs all of them and reports the ones that fail; the test is skipped when there is none.
    /// </summary>
    public void Run()
    {
        var target = GetTarget();
        using var runner = new Runner(target);
        if (!RunsAllInputs)
        {
            if (RunInput(runner) is { } failure)
                throw failure;

            return;
        }

        var count = 0;
        var failures = new List<FuzzRegressionException>();
        foreach (var inputCase in GetInputCases(target))
        {
            count++;
            if (inputCase.RunInput(runner) is { } failure)
            {
                failures.Add(failure);
            }
        }

        if (count == 0)
            throw new FuzzRegressionException(DynamicSkipToken + $"{target.FullName} has no inputs");

        if (failures.Count == 1)
            throw failures[0];

        if (failures.Count > 1)
        {
            var message = new StringBuilder();
            message.Append(CultureInfo.InvariantCulture, $"{failures.Count} of the {count} inputs of {target.FullName} fail:");
            foreach (var failure in failures.Take(MaxReportedFailures))
            {
                // Only the first line: the message of an input run in an agent process has the stack trace
                message.AppendLine().Append("- ").Append(failure.Message.Split('\n')[0].TrimEnd('\r'));
            }

            if (failures.Count > MaxReportedFailures)
            {
                message.AppendLine().Append(CultureInfo.InvariantCulture, $"- and {failures.Count - MaxReportedFailures} more");
            }

            throw new FuzzRegressionException(message.ToString(), failures[0]);
        }
    }

    /// <summary>How xUnit v3 recognizes an exception that skips the test (<c>Assert.Skip</c>), without a reference to its assertions.</summary>
    private const string DynamicSkipToken = "$XunitDynamicSkip$";

    private FuzzRegressionException? RunInput(Runner runner)
    {
        var input = GetInput(runner.Target);
        var failure = RunsOutOfProcess ? runner.RunInAgent(this, input) : runner.RunInProcess(this, input);
        if (failure is not null || !_checkMaxLength)
            return failure;

        var maxLength = runner.Target.Attribute.MaxLength > 0 ? runner.Target.Attribute.MaxLength : FuzzerOptions.DefaultMaxLength;
        if (input.Length <= maxLength)
            return null;

        return new FuzzRegressionException(string.Create(CultureInfo.InvariantCulture, $"The input {this} has {input.Length} bytes, more than the maximum length of {runner.Target.FullName} ({maxLength} bytes): the fuzzer truncates it, so it doesn't run this input. Increase {nameof(FuzzTargetAttribute.MaxLength)} of the target, or shorten the input ({nameof(FuzzRegressionTheoryAttribute.CheckMaxLength)} = false disables this check)"));
    }

    /// <summary>Runs inputs of a target: the call of the target is bound once, and they share the agent process.</summary>
    private sealed class Runner(FuzzTargetDescriptor target) : IDisposable
    {
        private readonly FuzzTargetInvoker _invoker = FuzzTargetInvoker.Create(target);
        private AgentProcess? _agent;
        private int _agentInputLength;

        public FuzzTargetDescriptor Target => target;

        public FuzzRegressionException? RunInProcess(FuzzRegressionCase inputCase, byte[] input)
        {
            ThrowingTraceListener.InstallForScopes();
            Exception? exception = null;
            var assertions = AssertionScope.Start();
            try
            {
                _invoker.InvokeAndWait(new FuzzInput(input));
            }
            catch (Exception ex)
            {
                exception = ex;
            }
            finally
            {
                AssertionScope.End();
            }

            exception = assertions.GetReportedException(target, exception);
            if (exception is null || target.IsIgnoredException(exception))
                return null;

            // Report the stack trace of the target, without the frames of the invoker and of this method
            return new FuzzRegressionException($"The input {inputCase} crashes {target.FullName}: {exception.GetType().FullName}: {exception.Message}", exception, CrashAnalyzer.RemoveFuzzerFrames(exception.StackTrace));
        }

        public FuzzRegressionException? RunInAgent(FuzzRegressionCase inputCase, byte[] input)
        {
            var result = GetAgent(input.Length).Run(input);
            if (!result.IsCrash)
                return null;

            var crash = result.Crash!;
            var details = crash.StackTrace;
            if (string.IsNullOrEmpty(details))
            {
                details = crash.Output;
            }

            var description = (crash.ExceptionType + " " + crash.Message).Trim();
            return new FuzzRegressionException($"The input {inputCase} crashes {target.FullName} ({crash.Kind.ToFileName()}){(description.Length > 0 ? ": " + description : "")}{Environment.NewLine}{details}".TrimEnd());
        }

        private AgentProcess GetAgent(int inputLength)
        {
            if (_agent is not null && inputLength > _agentInputLength)
            {
                _agent.Dispose();
                _agent = null;
            }

            if (_agent is null)
            {
                _agentInputLength = Math.Max(1024 * 1024, inputLength);
                _agent = AgentProcess.Start(new AgentProcessOptions
                {
                    TargetAssemblyPath = target.DeclaringType.Assembly.Location,
                    TargetName = target.FullName,
                    MaxInputLength = _agentInputLength,
                });
            }

            return _agent;
        }

        public void Dispose() => _agent?.Dispose();
    }

    /// <summary>
    /// Finds the targets <paramref name="name"/> designates in a type: a method marked with <see cref="FuzzTargetAttribute"/>,
    /// the targets of a provider, or a target of a provider. <see langword="null"/>: all the targets of the type.
    /// </summary>
    internal static IReadOnlyList<FuzzTargetDescriptor> FindTargets(Type type, string? name)
    {
        if (name is not null && FindMethodTarget(type, name) is { } methodTarget)
            return [methodTarget];

        var targets = GetTargets(type);
        if (name is null)
            return targets.Count > 0 ? targets : throw new FuzzTargetException($"'{type.FullName}' has no method marked with [FuzzTarget] nor member marked with [FuzzTargetProvider] that returns targets");

        if (type.GetMember(name, AllMethods).Any(member => member.IsDefined(typeof(FuzzTargetProviderAttribute))))
            return [.. targets.Where(target => target.ProviderName == name)];

        return [FindProvidedTarget(type, name) ?? throw new FuzzTargetException($"'{type.FullName}.{name}' is not a method marked with [FuzzTarget], a member marked with [FuzzTargetProvider], nor a target of a provider")];
    }

    private static IReadOnlyList<FuzzTargetDescriptor> GetTargets(Type type)
        => ProvidedTargets.GetOrAdd(type, static type => new(() => FuzzTargetDiscovery.Discover(type))).Value;

    private static FuzzTargetDescriptor? FindProvidedTarget(Type type, string name)
        => GetTargets(type).FirstOrDefault(target => target.Definition is not null && target.Name == name);

    private static FuzzTargetDescriptor? FindMethodTarget(Type type, string methodName)
    {
        var methods = type.GetMethods(AllMethods).Where(m => m.Name == methodName && m.IsDefined(typeof(FuzzTargetAttribute))).ToList();
        return methods.Count switch
        {
            1 => FuzzTargetDescriptor.FromMethod(methods[0]),
            0 => null,
            _ => throw new FuzzTargetException($"Several methods '{type.FullName}.{methodName}' are marked with [FuzzTarget]"),
        };
    }

    private FuzzTargetDescriptor GetTarget()
    {
        var type = Type.GetType(_targetType, throwOnError: true)!;
        var target = _isProvided ? FindProvidedTarget(type, _targetMethodName) : FindMethodTarget(type, _targetMethodName);
        return target ?? throw new FuzzTargetException($"The fuzz target '{type.FullName}.{_targetMethodName}' doesn't exist anymore");
    }

    private static string GetSeedName(FuzzSeedAttribute seed, bool isProvided)
    {
        if (seed.Name is not null)
            return seed.Name;

        var text = seed.Text;
        if (text is null && isProvided && System.Text.Unicode.Utf8.IsValid(seed.Data))
        {
            // The seeds of a provider are always bytes
            text = Encoding.UTF8.GetString(seed.Data);
        }

        if (text is not null)
            return Escape(text.Length <= 32 ? text : text[..(char.IsHighSurrogate(text[31]) ? 31 : 32)]) + (text.Length <= 32 ? "" : "…");

        var hex = Convert.ToHexString(seed.Data.AsSpan(0, Math.Min(seed.Data.Length, 16)));
        return seed.Data.Length <= 16 ? hex : hex + "…";
    }

    /// <summary>Escapes the control characters, so the name of the test is a single readable line.</summary>
    private static string Escape(string text)
    {
        if (!text.Any(char.IsControl))
            return text;

        var result = new StringBuilder(text.Length + 8);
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

    /// <summary>
    /// The name of the case: <c>&lt;target&gt;/&lt;file&gt;</c>, <c>&lt;target&gt;/Corpus/&lt;file&gt;</c>,
    /// <c>&lt;target&gt;/[FuzzSeed] &lt;value&gt;</c>, <c>&lt;target&gt;/Seeds[&lt;index&gt;] &lt;value&gt;</c> for a target of a
    /// provider, or <c>&lt;target&gt;</c> when the case <see cref="RunsAllInputs"/>.
    /// </summary>
    public override string ToString() => _source switch
    {
        Sources.Regression => _targetName + "/" + _relativePath,
        Sources.Corpus => _targetName + "/" + FuzzProjectLayout.CorpusFolderName + "/" + _relativePath,
        Sources.Seed when _isProvided => string.Create(CultureInfo.InvariantCulture, $"{_targetName}/Seeds[{_seedIndex}] {_seedName}"),
        Sources.Seed => _targetName + "/[FuzzSeed] " + _seedName,
        _ => _targetName,
    };

    void IXunitSerializable.Deserialize(IXunitSerializationInfo info)
    {
        _targetType = info.GetValue<string>("type")!;
        _targetMethodName = info.GetValue<string>("method")!;
        _targetName = info.GetValue<string>("name")!;
        _isProvided = info.GetValue<bool>("provided");
        _source = info.GetValue<string>("source")!;
        _path = info.GetValue<string>("path");
        _relativePath = info.GetValue<string>("relativePath");
        _seedIndex = int.Parse(info.GetValue<string>("seed")!, CultureInfo.InvariantCulture);
        _seedName = info.GetValue<string>("seedName");
        _regressionsDirectory = info.GetValue<string>("regressions");
        _corpusDirectory = info.GetValue<string>("corpus");
        _includeSeeds = info.GetValue<bool>("includeSeeds");
        _outOfProcess = info.GetValue<bool>("outOfProcess");
        _checkMaxLength = info.GetValue<bool>("checkMaxLength");
    }

    void IXunitSerializable.Serialize(IXunitSerializationInfo info)
    {
        info.AddValue("type", _targetType);
        info.AddValue("method", _targetMethodName);
        info.AddValue("name", _targetName);
        info.AddValue("provided", _isProvided);
        info.AddValue("source", _source);
        info.AddValue("path", _path);
        info.AddValue("relativePath", _relativePath);
        info.AddValue("seed", _seedIndex.ToString(CultureInfo.InvariantCulture));
        info.AddValue("seedName", _seedName);
        info.AddValue("regressions", _regressionsDirectory);
        info.AddValue("corpus", _corpusDirectory);
        info.AddValue("includeSeeds", _includeSeeds);
        info.AddValue("outOfProcess", _outOfProcess);
        info.AddValue("checkMaxLength", _checkMaxLength);
    }
}
