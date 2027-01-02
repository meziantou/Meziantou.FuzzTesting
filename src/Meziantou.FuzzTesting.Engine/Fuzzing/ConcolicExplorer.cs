using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>The symbolic trace of one execution of a target instrumented for concolic execution.</summary>
public sealed class ConcolicTrace
{
    public ConcolicTrace(SymbolicNode[] nodes, SymbolicBranch[] branches, bool overflow)
    {
        Nodes = nodes;
        Branches = branches;
        Overflow = overflow;
    }

    /// <summary>The expression nodes; node 0 is unused (it means "concrete value").</summary>
    public SymbolicNode[] Nodes { get; }

    /// <summary>The branches that depend on the input, in execution order.</summary>
    public SymbolicBranch[] Branches { get; }

    /// <summary>The trace was cut because the node or branch capacity was reached.</summary>
    public bool Overflow { get; }

    /// <summary>Copies the trace from the shared memory of an agent; <see langword="null"/> if the agent has no symbolic trace.</summary>
    public static unsafe ConcolicTrace? Read(SharedMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return Read(memory.Symbolic);
    }

    /// <summary>Copies a trace; <see langword="null"/> if <paramref name="header"/> is null.</summary>
    public static unsafe ConcolicTrace? Read(SymbolicTraceHeader* header)
    {
        if (header is null)
            return null;

        return new ConcolicTrace(SymbolicTraceHeader.GetNodes(header).ToArray(), SymbolicTraceHeader.GetBranches(header).ToArray(), header->Overflow != 0);
    }
}

/// <summary>An input variable of a concolic problem.</summary>
/// <param name="ReadIndex">The read of the input the variable comes from.</param>
/// <param name="ByteIndex">For a byte of a byte array read or an ASCII character of a string read, the index of the byte in the read; otherwise -1 (the integer value of the read).</param>
/// <param name="DigitCount">For a number parsed from the text of the read, the number of its digits from <paramref name="ByteIndex"/>.</param>
/// <param name="ByteCount">
/// For a character of a string read that is decoded from several bytes (a UTF-8 sequence, an escaped backslash...), their number
/// from <paramref name="ByteIndex"/>: the variable is the character (16 bits), written back with as many bytes as it needs.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ConcolicVariable(int ReadIndex, int ByteIndex, int DigitCount = 0, int ByteCount = 0);

/// <summary>A branch outcome to reach: a solver problem (the path to the branch and the negated branch).</summary>
public sealed class ConcolicTarget
{
    internal ConcolicTarget(int site, int outcome, SolverProblem problem, Dictionary<int, ConcolicVariable> variables)
    {
        Site = site;
        Outcome = outcome;
        Problem = problem;
        Variables = variables;
    }

    public int Site { get; }

    /// <summary>The outcome to reach: 0 or 1 for a condition, the case index (or -1 for the default case) for a switch.</summary>
    public int Outcome { get; }

    public SolverProblem Problem { get; }

    /// <summary>The input value each variable of the problem stands for.</summary>
    public IReadOnlyDictionary<int, ConcolicVariable> Variables { get; }

    public override string ToString() => string.Join(" && ", Problem.Constraints);
}

/// <summary>
/// Concolic exploration (generational search): for each branch of a trace whose other outcome was never seen, builds
/// the constraints of the path up to the branch with the branch negated, and turns the solutions into new inputs.
/// </summary>
public sealed class ConcolicExplorer
{
    /// <summary>Maximum number of targets built from one trace.</summary>
    public const int MaxTargetsPerTrace = 32;

    /// <summary>Maximum number of attempts to reach the same branch outcome.</summary>
    public const int MaxAttempts = 3;

    /// <summary>Maximum number of path constraints kept in a problem (the closest to the branch).</summary>
    public const int MaxPathConstraints = 64;

    /// <summary>Expressions deeper than this are not tracked (concrete value).</summary>
    public const int MaxExpressionDepth = 100;

    private const int MaxSwitchCases = 16;

    /// <summary>The most digits of a number parsed from the input (<c>int.Parse</c>): 9 digits never overflow.</summary>
    private const int MaxParsedDigits = 9;

    private const long MaxParsedNumber = 999_999_999;

    /// <summary>
    /// The occurrences of a branch in a trace (the iterations of a loop) are distinct targets up to this one; the later ones are one target.
    /// </summary>
    private const int MaxOccurrence = 8;

    private readonly HashSet<(int Site, int Outcome, int Occurrence)> _seen = [];
    private readonly Dictionary<(int Site, int Outcome, int Occurrence), int> _attempts = [];
    private readonly Dictionary<(int Site, int Outcome, int Occurrence), int> _skips = [];

    /// <summary>
    /// Returns whether an outcome (site, outcome, number of times the execution takes it) is already covered by the fuzzer:
    /// it is not a target. <see langword="null"/> to target every outcome not seen in the traces. The number of times
    /// matters for a branch in a loop: an input that takes the outcome one more time has new coverage (hit counts).
    /// </summary>
    public Func<int, int, int, bool>? IsCovered { get; init; }

    /// <summary>Number of outcomes not targeted because <see cref="IsCovered"/> returned <see langword="true"/>.</summary>
    public int CoveredOutcomeCount { get; private set; }

    /// <summary>Number of distinct branch outcomes seen in the traces (the first occurrences of a branch are distinct outcomes).</summary>
    public int SeenOutcomeCount => _seen.Count;

    /// <summary>
    /// Returns whether an outcome that was not targeted because it looked covered (see <see cref="GetTargets"/>) is still
    /// worth a try: no trace took it.
    /// </summary>
    public bool IsMissing((int Site, int Outcome, int Occurrence) outcome) => !_seen.Contains(outcome) && _attempts.GetValueOrDefault(outcome) < MaxAttempts;

    /// <summary>Returns the branch outcomes to try to reach from this trace, most recent first in the path.</summary>
    /// <param name="trace">The trace.</param>
    /// <param name="input">The input of the trace.</param>
    /// <param name="reads">The reads of the input.</param>
    /// <param name="skipped">
    /// Receives the outcomes that are not targeted because <see cref="IsCovered"/> returned <see langword="true"/>, for the
    /// first traces that skip them. Two edges can share an entry of the coverage map, so an outcome can look covered when no
    /// input takes it. <see langword="null"/> to target them too: once all the inputs are traced, the covered outcomes were seen.
    /// </param>
    public List<ConcolicTarget> GetTargets(ConcolicTrace trace, ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads, List<(int Site, int Outcome, int Occurrence)>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(reads);

        // Occurrence of each branch of the trace: a condition checked in a loop is a distinct target at each iteration
        var occurrences = new int[trace.Branches.Length];
        var counts = new Dictionary<int, int>();
        for (var i = 0; i < trace.Branches.Length; i++)
        {
            var site = trace.Branches[i].Site;
            var count = counts.GetValueOrDefault(site);
            occurrences[i] = Math.Min(count, MaxOccurrence);
            counts[site] = count + 1;
            _seen.Add((site, trace.Branches[i].Outcome, occurrences[i]));
        }

        var builder = new ExpressionBuilder(trace, input, reads);
        var outcomeCounts = new Dictionary<(int Site, int Outcome), int>(); // The times each outcome was taken so far
        var result = new List<ConcolicTarget>();
        var path = new List<SolverConstraint>(); // Constraint of each branch that could be converted, in order
        var targeted = new HashSet<(int, int, int)>();
        for (var i = 0; i < trace.Branches.Length; i++)
        {
            var branch = trace.Branches[i];
            var expression = builder.Get(branch.Node);
            var outcomeCount = outcomeCounts.GetValueOrDefault((branch.Site, branch.Outcome));
            outcomeCounts[(branch.Site, branch.Outcome)] = outcomeCount + 1;
            if (expression is null)
                continue;

            if (result.Count < MaxTargetsPerTrace)
            {
                foreach (var outcome in GetOtherOutcomes(branch))
                {
                    var key = (branch.Site, outcome, occurrences[i]);
                    if (_seen.Contains(key) || !targeted.Add(key) || _attempts.GetValueOrDefault(key) >= MaxAttempts)
                        continue;

                    var constraint = ToConstraint(expression, branch, outcome);
                    if (constraint is null)
                        continue;

                    if (skipped is not null && IsCovered?.Invoke(branch.Site, outcome, outcomeCounts.GetValueOrDefault((branch.Site, outcome)) + 1) == true)
                    {
                        CoveredOutcomeCount++;
                        var skips = _skips.GetValueOrDefault(key);
                        if (skips < MaxAttempts)
                        {
                            _skips[key] = skips + 1;
                            skipped.Add(key);
                        }

                        continue;
                    }

                    _attempts[key] = _attempts.GetValueOrDefault(key) + 1;
                    result.Add(CreateTarget(branch.Site, outcome, constraint, path, builder));
                    if (result.Count >= MaxTargetsPerTrace)
                        break;
                }
            }

            var observed = ToConstraint(expression, branch, branch.Outcome);
            if (observed is not null)
            {
                path.Add(observed);
            }
        }

        return result;
    }

    /// <summary>Returns the input that the solution of a target describes, or <see langword="null"/> if it can't be written.</summary>
    public static byte[]? ApplyModel(ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads, ConcolicTarget target, IReadOnlyDictionary<int, ulong> model)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(model);

        var bytes = input.ToArray();
        var values = new Dictionary<int, long>();
        var splices = new List<(int Offset, int Length, byte[] Bytes, int ReadIndex)>();
        foreach (var (id, value) in model)
        {
            if (!target.Variables.TryGetValue(id, out var variable) || (uint)variable.ReadIndex >= (uint)reads.Count)
                continue;

            var read = reads[variable.ReadIndex];
            if (variable.DigitCount > 0)
            {
                // A parsed number: its digits are replaced, by a longer or shorter text in the remaining string (the last read)
                var offset = read.Offset + variable.ByteIndex;
                var text = (value & 0xFFFFFFFF).ToString(CultureInfo.InvariantCulture);
                if (read.Kind != FuzzInputReadKind.RemainingString)
                {
                    text = text.PadLeft(variable.DigitCount, '0');
                }

                if (offset + variable.DigitCount > bytes.Length || (text.Length != variable.DigitCount && read.Kind != FuzzInputReadKind.RemainingString))
                    return null;

                splices.Add((offset, variable.DigitCount, Encoding.ASCII.GetBytes(text), variable.ReadIndex));
            }
            else if (variable.ByteCount > 0)
            {
                // A character decoded from several bytes: its new encoding replaces them
                var offset = read.Offset + variable.ByteIndex;
                var encoded = EncodeCharacter((char)value, read);
                if (encoded is null || variable.ByteIndex + variable.ByteCount > read.Length || offset + variable.ByteCount > bytes.Length)
                    return null;

                splices.Add((offset, variable.ByteCount, encoded, variable.ReadIndex));
            }
            else if (variable.ByteIndex >= 0)
            {
                var offset = read.Offset + variable.ByteIndex;
                if (variable.ByteIndex >= read.Length || offset >= bytes.Length)
                    return null;

                if (read.Kind == FuzzInputReadKind.String && (byte)value == (byte)'\\')
                {
                    // An unescaped backslash is the end of the string
                    splices.Add((offset, 1, EncodeCharacter('\\', read)!, variable.ReadIndex));
                    continue;
                }

                bytes[offset] = (byte)value;
            }
            else
            {
                if (!InputFields.TryGetIntegerType(read.Kind, out var fieldWidth, out var fieldSigned))
                    return null;

                var width = target.Problem.GetVariable(id).Width;
                var signed = fieldSigned || read.Kind == FuzzInputReadKind.IntegerInRange;
                values[variable.ReadIndex] = signed ? BitVector.ToSigned(value, Math.Min(width, fieldWidth)) : unchecked((long)(value & BitVector.Mask(Math.Min(width, fieldWidth))));
            }
        }

        // From the end: a number or a character of another length moves the bytes after it. The integer fields re-encoded
        // below must not move: only those before it can change
        var lastValue = values.Count == 0 ? -1 : values.Keys.Max();
        foreach (var (offset, length, replacement, readIndex) in splices.OrderByDescending(splice => splice.Offset))
        {
            if (replacement.Length != length && readIndex < lastValue)
                return null;

            bytes = [.. bytes.AsSpan(0, offset), .. replacement, .. bytes.AsSpan(offset + length)];
        }

        return values.Count == 0 ? bytes : InputFields.Apply(bytes, reads, values);
    }

    /// <summary>The bytes of a character in a string read, or <see langword="null"/> for a surrogate the decoding of the read can't give.</summary>
    internal static byte[]? EncodeCharacter(char value, FuzzInputRead read)
    {
        byte[] bytes;
        if (char.IsSurrogate(value))
        {
            if (!read.IsLosslessString)
                return null;

            bytes = LosslessUtf8Encoding.Instance.GetBytes(value.ToString());
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(value.ToString());
        }

        return read.Kind == FuzzInputReadKind.String ? Mutations.TypedFieldMutator.EncodeVariableLength(bytes, terminate: false) : bytes;
    }

    private static IEnumerable<int> GetOtherOutcomes(SymbolicBranch branch)
    {
        if (branch.Kind == SymbolicBranchKind.Condition)
        {
            yield return branch.Outcome == 0 ? 1 : 0;
            yield break;
        }

        if (branch.Outcome != -1)
            yield return -1;

        for (var i = 0; i < Math.Min(branch.CaseCount, MaxSwitchCases); i++)
        {
            if (i != branch.Outcome)
                yield return i;
        }
    }

    private static SolverConstraint? ToConstraint(SolverExpression expression, SymbolicBranch branch, int outcome)
    {
        if (branch.Kind == SymbolicBranchKind.Switch)
        {
            return outcome < 0
                ? new SolverConstraint(ComparisonOperator.GreaterThanOrEqualUnsigned, expression, SolverExpression.Constant((ulong)branch.CaseCount, expression.Width))
                : new SolverConstraint(ComparisonOperator.Equal, expression, SolverExpression.Constant((ulong)outcome, expression.Width));
        }

        if (expression is ConditionExpression condition)
        {
            var op = outcome != 0 ? condition.Operator : BitVector.Negate(condition.Operator);
            return new SolverConstraint(op, condition.Left, condition.Right);
        }

        return new SolverConstraint(outcome != 0 ? ComparisonOperator.NotEqual : ComparisonOperator.Equal, expression, SolverExpression.Constant(0, expression.Width));
    }

    private static ConcolicTarget CreateTarget(int site, int outcome, SolverConstraint constraint, List<SolverConstraint> path, ExpressionBuilder builder)
    {
        // Keep the path constraints that share variables (directly or through other constraints) with the branch
        var variables = new HashSet<int>(constraint.Variables);
        var selected = new List<SolverConstraint>();
        var remaining = new List<SolverConstraint>();
        var keys = new HashSet<string>(StringComparer.Ordinal) { constraint.ToString() };
        for (var i = path.Count - 1; i >= 0; i--)
        {
            if (keys.Add(path[i].ToString()))
            {
                remaining.Add(path[i]);
            }
        }

        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i < remaining.Count && selected.Count < MaxPathConstraints; i++)
            {
                var candidate = remaining[i];
                var candidateVariables = candidate.Variables.ToList();
                if (!candidateVariables.Exists(variables.Contains))
                    continue;

                selected.Add(candidate);
                variables.UnionWith(candidateVariables);
                remaining.RemoveAt(i);
                i--;
                changed = true;
            }
        }
        while (changed && selected.Count < MaxPathConstraints);

        var problem = new SolverProblem();
        problem.Constraints.Add(constraint);
        problem.Constraints.AddRange(selected);
        var ranges = GetRanges(problem.Constraints);
        var map = new Dictionary<int, ConcolicVariable>();
        foreach (var id in variables.Order())
        {
            var variable = builder.GetVariable(id);
            if (ranges.TryGetValue(id, out var range))
            {
                variable = variable with { Minimum = Math.Max(range.Minimum, variable.Minimum ?? long.MinValue), Maximum = Math.Min(range.Maximum, variable.Maximum ?? long.MaxValue) };
            }

            problem.Variables.Add(variable);
            map[id] = builder.GetVariableSource(id);
        }

        return new ConcolicTarget(site, outcome, problem, map);
    }

    /// <summary>
    /// The ranges of the variables given by the constraints <c>(x - c) &lt;=u k</c> (the digits parsed by <c>int.Parse</c>):
    /// <c>c &lt;= x &lt;= c + k</c>. The solver keeps its candidates in the range, and finds the digits of a number from the
    /// most significant one.
    /// </summary>
    private static Dictionary<int, (long Minimum, long Maximum)> GetRanges(List<SolverConstraint> constraints)
    {
        var ranges = new Dictionary<int, (long Minimum, long Maximum)>();
        foreach (var constraint in constraints)
        {
            if (constraint.Operator != ComparisonOperator.LessThanOrEqualUnsigned
                || constraint.LeftExpression is not BinaryExpression { Operator: BinaryOperator.Subtract, Right: ConstantExpression offset } difference
                || constraint.RightExpression is not ConstantExpression limit
                || Unwrap(difference.Left) is not VariableExpression variable)
            {
                continue;
            }

            var mask = variable.VariableWidth >= 64 ? ulong.MaxValue : (1UL << variable.VariableWidth) - 1;
            if (offset.Value > mask || limit.Value > mask || offset.Value + limit.Value > mask)
                continue;

            var range = ((long)offset.Value, (long)(offset.Value + limit.Value));
            ranges[variable.VariableId] = ranges.TryGetValue(variable.VariableId, out var existing)
                ? (Math.Max(existing.Minimum, range.Item1), Math.Min(existing.Maximum, range.Item2))
                : range;
        }

        return ranges;

        static SolverExpression Unwrap(SolverExpression expression) => expression is ExtendExpression { Signed: false } extend ? extend.Operand : expression;
    }

    /// <summary>Converts the nodes of a trace to solver expressions.</summary>
    private sealed class ExpressionBuilder
    {
        private readonly ConcolicTrace _trace;
        private readonly byte[] _input;
        private readonly IReadOnlyList<FuzzInputRead> _reads;
        private readonly SolverExpression?[] _expressions;
        private readonly int[] _depths;
        private readonly bool[] _built;
        private readonly Dictionary<ConcolicVariable, int> _variableIds = [];
        private readonly Dictionary<int, StringReadLayout> _strings = [];
        private readonly List<(ConcolicVariable Source, SolverVariable Variable)> _variables = [];

        public ExpressionBuilder(ConcolicTrace trace, ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads)
        {
            _trace = trace;
            _input = input.ToArray();
            _reads = reads;
            _expressions = new SolverExpression?[trace.Nodes.Length];
            _depths = new int[trace.Nodes.Length];
            _built = new bool[trace.Nodes.Length];
        }

        public SolverVariable GetVariable(int id) => _variables[id].Variable;

        public ConcolicVariable GetVariableSource(int id) => _variables[id].Source;

        public SolverExpression? Get(int node)
        {
            if (node <= 0 || node >= _trace.Nodes.Length)
                return null;

            if (_built[node])
                return _expressions[node];

            // Build the operands first, without recursion (operands always have a lower index than the node)
            var stack = new Stack<int>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                var current = stack.Peek();
                if (_built[current])
                {
                    stack.Pop();
                    continue;
                }

                var n = _trace.Nodes[current];
                var pending = false;
                foreach (var operand in GetOperands(n).Reverse()) // The left operand is built (and its variables numbered) first
                {
                    if (operand > 0 && operand < current && !_built[operand])
                    {
                        stack.Push(operand);
                        pending = true;
                    }
                }

                if (pending)
                    continue;

                stack.Pop();
                _built[current] = true;
                _expressions[current] = Build(current, out _depths[current]);
            }

            return _expressions[node];
        }

        private static IEnumerable<int> GetOperands(SymbolicNode node)
        {
            switch (node.Op)
            {
                case SymbolicOp.Variable or SymbolicOp.Constant or SymbolicOp.ParsedNumber or SymbolicOp.None:
                    yield break;

                case SymbolicOp.Neg or SymbolicOp.Not or SymbolicOp.ZeroExtend or SymbolicOp.SignExtend or SymbolicOp.Truncate:
                    yield return node.Left;
                    break;

                default:
                    yield return node.Left;
                    yield return node.Right;
                    break;
            }
        }

        private SolverExpression? Operand(int node, int index, ref int depth)
        {
            if (node <= 0 || node >= index)
                return null;

            depth = Math.Max(depth, _depths[node] + 1);
            return _expressions[node];
        }

        private SolverExpression? Build(int index, out int depth)
        {
            depth = 1;
            var node = _trace.Nodes[index];
            switch (node.Op)
            {
                case SymbolicOp.Constant:
                    return node.Width is >= 1 and <= 64 ? SolverExpression.Constant(unchecked((ulong)node.Value), node.Width) : null;

                case SymbolicOp.Variable:
                    return CreateVariable(node);

                case SymbolicOp.ParsedNumber:
                    return CreateParsedNumber(node);
            }

            return BuildOperation(node, index, ref depth);
        }

        private SolverExpression? BuildOperation(SymbolicNode node, int limit, ref int depth)
        {
            var left = Operand(node.Left, limit, ref depth);
            if (left is null)
                return null;

            SolverExpression? result;
            switch (node.Op)
            {
                case SymbolicOp.Neg:
                    result = new UnaryExpression(UnaryOperator.Negate, left);
                    break;
                case SymbolicOp.Not:
                    result = new UnaryExpression(UnaryOperator.Not, left);
                    break;
                case SymbolicOp.ZeroExtend:
                    result = left.Resize(node.Width, signed: false);
                    break;
                case SymbolicOp.SignExtend:
                    result = left.Resize(node.Width, signed: true);
                    break;
                case SymbolicOp.Truncate:
                    result = left.Resize(node.Width, signed: false);
                    break;
                case SymbolicOp.Compare:
                    {
                        var right = Operand(node.Right, limit, ref depth);
                        if (right is null)
                            return null;

                        right = right.Resize(left.Width, signed: false);
                        result = new ConditionExpression((ComparisonOperator)node.Comparison, left, right, node.Width is >= 1 and <= 64 ? node.Width : 32);
                        break;
                    }

                default:
                    {
                        var op = ToBinaryOperator(node.Op);
                        var right = Operand(node.Right, limit, ref depth);
                        if (op is null || right is null)
                            return null;

                        left = left.Resize(node.Width, signed: false);
                        right = right.Resize(node.Width, signed: false);
                        result = new BinaryExpression(op.Value, left, right);
                        break;
                    }
            }

            return depth > MaxExpressionDepth || (result.Width != node.Width && node.Op != SymbolicOp.Compare) ? null : result;
        }

        private SolverExpression? CreateVariable(SymbolicNode node)
        {
            var readIndex = unchecked((int)node.Value);
            if ((uint)readIndex >= (uint)_reads.Count || node.Width is < 1 or > 64)
                return null;

            var read = _reads[readIndex];
            if (node.Left >= 0)
            {
                if (read.Kind is FuzzInputReadKind.String or FuzzInputReadKind.RemainingString)
                    return CreateCharacter(node, readIndex, read);

                // A byte of a byte array read: only plain bytes can be written back
                if (read.Kind is not (FuzzInputReadKind.Bytes or FuzzInputReadKind.RemainingBytes) || node.Left >= read.Length || read.Offset + node.Left >= _input.Length)
                    return null;

                // A character of ASCII text in the bytes (16 bits, see Symbolic.DeriveCreatedString): a 7-bit variable, so the
                // text stays ASCII (one byte per character) and the string decoded from the bytes keeps its layout
                var source = new ConcolicVariable(readIndex, node.Left);
                var byteValue = _input[read.Offset + node.Left];
                var isCharacter = node.Width == 16 && byteValue < 0x80;
                var id = GetOrAddVariable(source, () => new SolverVariable(0, isCharacter ? 7 : 8) { CurrentValue = byteValue, Name = $"read{readIndex}[{node.Left}]" });
                var width = _variables[id].Variable.Width;
                return SolverExpression.Variable(id, width).Resize(node.Width, signed: false);
            }

            var currentValue = InputFields.ReadValue(_input, read);
            if (!InputFields.TryGetIntegerType(read.Kind, out var fieldWidth, out _) || (read.Kind != FuzzInputReadKind.IntegerInRange && fieldWidth != node.Width))
            {
                // Can't be written back: use the value the target read
                return SolverExpression.Constant(unchecked((ulong)currentValue), node.Width);
            }

            var integer = new ConcolicVariable(readIndex, -1);
            var variableId = GetOrAddVariable(integer, () => new SolverVariable(0, node.Width)
            {
                CurrentValue = unchecked((ulong)currentValue) & BitVector.Mask(node.Width),
                Minimum = read.Kind == FuzzInputReadKind.IntegerInRange ? Math.Max(read.Minimum, MinValue(node.Width)) : null,
                Maximum = read.Kind == FuzzInputReadKind.IntegerInRange ? Math.Min(read.Maximum, MaxValue(node.Width)) : null,
                Name = $"read{readIndex}",
            });

            return SolverExpression.Variable(variableId, node.Width);
        }

        // Character Left of a string read, whose value is Right: a 7-bit variable for the byte it comes from (so that the solution is ASCII,
        // one byte per character), a 16-bit variable for the bytes it comes from (multi-byte UTF-8 sequence, escaped backslash...), or its
        // value for half of a surrogate pair
        private SolverExpression CreateCharacter(SymbolicNode node, int readIndex, FuzzInputRead read)
        {
            var value = SolverExpression.Constant(unchecked((ulong)node.Right) & BitVector.Mask(node.Width), node.Width);
            if (!_strings.TryGetValue(readIndex, out var layout))
            {
                layout = StringReadLayout.Decode(_input, read);
                _strings[readIndex] = layout;
            }

            var index = node.Left;
            if (index >= layout.Text.Length || layout.Text[index] != node.Right)
                return value;

            // An invalid byte is one byte too, but the character is not its value (U+FFFD, or an unpaired surrogate)
            if (layout.ByteIndexes[index] < 0 || node.Right >= 0x80)
            {
                var (start, length) = layout.ByteRanges[index];
                var isPair = index + 1 < layout.ByteRanges.Length && layout.ByteRanges[index + 1].Start < 0;
                if (start < 0 || isPair || node.Width < 16)
                    return value;

                var character = new ConcolicVariable(readIndex, start, ByteCount: length);
                var characterId = GetOrAddVariable(character, () => new SolverVariable(0, 16) { CurrentValue = layout.Text[index], Name = $"read{readIndex}[{start}..{start + length}]" });
                return SolverExpression.Variable(characterId, 16).Resize(node.Width, signed: false);
            }

            var byteIndex = layout.ByteIndexes[index];
            var source = new ConcolicVariable(readIndex, byteIndex);
            var id = GetOrAddVariable(source, () => new SolverVariable(0, 7) { CurrentValue = _input[read.Offset + byteIndex] & 0x7FUL, Name = $"read{readIndex}[{byteIndex}]" });
            return SolverExpression.Variable(id, 7).Resize(node.Width, signed: false);
        }

        // A number parsed from the digits Left to Left + Right of a string read: a variable for the number, written back as
        // decimal text (the digits must each come from one byte, in a row). Its range is the numbers of as many digits, or
        // of up to 9 digits in the remaining string (nothing after it moves when it gets longer).
        private SolverExpression? CreateParsedNumber(SymbolicNode node)
        {
            var readIndex = unchecked((int)node.Value);
            if ((uint)readIndex >= (uint)_reads.Count || node.Width != 32 || node.Right is < 1 or > MaxParsedDigits)
                return null;

            var read = _reads[readIndex];
            if (read.Kind is not (FuzzInputReadKind.String or FuzzInputReadKind.RemainingString))
                return null;

            if (!_strings.TryGetValue(readIndex, out var layout))
            {
                layout = StringReadLayout.Decode(_input, read);
                _strings[readIndex] = layout;
            }

            var first = node.Left;
            var count = node.Right;
            if (first < 0 || first + count > layout.Text.Length || layout.ByteIndexes[first] < 0)
                return null;

            var byteIndex = layout.ByteIndexes[first];
            var value = 0L;
            for (var i = 0; i < count; i++)
            {
                if (!char.IsAsciiDigit(layout.Text[first + i]) || layout.ByteIndexes[first + i] != byteIndex + i)
                    return null;

                value = (value * 10) + (layout.Text[first + i] - '0');
            }

            var source = new ConcolicVariable(readIndex, byteIndex, count);
            var maximum = read.Kind == FuzzInputReadKind.RemainingString ? MaxParsedNumber : (long)Math.Pow(10, count) - 1;
            var id = GetOrAddVariable(source, () => new SolverVariable(0, 32) { CurrentValue = (ulong)value, Minimum = 0, Maximum = maximum, Name = $"read{readIndex}[{byteIndex}..{byteIndex + count}]" });
            return SolverExpression.Variable(id, 32);
        }

        private int GetOrAddVariable(ConcolicVariable source, Func<SolverVariable> create)
        {
            if (_variableIds.TryGetValue(source, out var id))
                return id;

            id = _variables.Count;
            var variable = create() with { Id = id };
            _variables.Add((source, variable));
            _variableIds[source] = id;
            return id;
        }

        private static long MinValue(int width) => width >= 64 ? long.MinValue : -(1L << (width - 1));

        private static long MaxValue(int width) => width >= 64 ? long.MaxValue : (1L << (width - 1)) - 1;

        private static BinaryOperator? ToBinaryOperator(SymbolicOp op) => op switch
        {
            SymbolicOp.Add => BinaryOperator.Add,
            SymbolicOp.Sub => BinaryOperator.Subtract,
            SymbolicOp.Mul => BinaryOperator.Multiply,
            SymbolicOp.DivSigned => BinaryOperator.DivideSigned,
            SymbolicOp.DivUnsigned => BinaryOperator.DivideUnsigned,
            SymbolicOp.RemSigned => BinaryOperator.RemainderSigned,
            SymbolicOp.RemUnsigned => BinaryOperator.RemainderUnsigned,
            SymbolicOp.And => BinaryOperator.And,
            SymbolicOp.Or => BinaryOperator.Or,
            SymbolicOp.Xor => BinaryOperator.Xor,
            SymbolicOp.ShiftLeft => BinaryOperator.ShiftLeft,
            SymbolicOp.ShiftRightSigned => BinaryOperator.ShiftRightSigned,
            SymbolicOp.ShiftRightUnsigned => BinaryOperator.ShiftRightUnsigned,
            _ => null,
        };
    }
}
