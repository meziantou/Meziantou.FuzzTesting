using System.Runtime.InteropServices;
using Meziantou.FuzzTesting.Runtime;
using Meziantou.FuzzTesting.Solver;

namespace Meziantou.FuzzTesting.Engine.Fuzzing;

/// <summary>A comparison of an execution: its site and the number of times the site was hit before.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ComparisonKey(int Site, int Occurrence);

/// <summary>How an operand of a comparison depends on the input.</summary>
public abstract record OperandModel
{
#pragma warning disable CA1034 // The cases of the union
    /// <summary>The operand does not depend on the input fields that were tried.</summary>
    public sealed record Constant(ulong Value) : OperandModel;

    /// <summary>The operand is <c>Coefficient * extend(field) + Offset</c>.</summary>
    public sealed record Linear(InputField Field, ulong Coefficient, ulong Offset, bool SignExtend) : OperandModel;

    /// <summary>The operand depends on the input in a way that can't be expressed.</summary>
    public sealed record Opaque : OperandModel;
#pragma warning restore CA1034
}

/// <summary>An integer comparison of an execution, with the dependency of its operands on the input.</summary>
public sealed record ComparisonModel(ComparisonKey Key, CmpLogEntry Entry, OperandModel Operand1, OperandModel Operand2)
{
    public int Width => Entry.IntegerSize * 8;

    public bool IsSolvable => Operand1 is not OperandModel.Opaque && Operand2 is not OperandModel.Opaque && (Operand1 is OperandModel.Linear || Operand2 is OperandModel.Linear);

    public IEnumerable<InputField> Fields
    {
        get
        {
            if (Operand1 is OperandModel.Linear linear1)
                yield return linear1.Field;

            if (Operand2 is OperandModel.Linear linear2)
                yield return linear2.Field;
        }
    }
}

/// <summary>A comparison site, and the outcomes observed so far.</summary>
public sealed class ComparisonSite(int site)
{
    public int Site { get; } = site;

    /// <summary>Whether the comparison was seen false.</summary>
    public bool SeenFalse { get; set; }

    /// <summary>Whether the comparison was seen true.</summary>
    public bool SeenTrue { get; set; }

    /// <summary>The number of executions (with cmp log) where the site was hit.</summary>
    public int Observations { get; set; }

    /// <summary>The smallest corpus entry that hits the site.</summary>
    public CorpusEntry? Entry { get; set; }

    public int Attempts { get; set; }

    public long NextAttempt { get; set; }

    /// <summary>Only one outcome was observed.</summary>
    public bool IsStuck => SeenFalse != SeenTrue;
}

/// <summary>
/// Comparison-guided solving: finds comparisons that always go the same way (stuck branches), infers how their
/// operands depend on the input fields (colorization: change a field and see which operands change, then fit
/// <c>a*x+b</c>), and builds a problem for the solver to make the branch go the other way while keeping the other
/// comparisons of the execution (path prefix) as they were.
/// </summary>
public sealed class BranchSolver
{
    public const int MinObservations = 4;
    public const int MaxAttempts = 4;
    public const int MaxFields = 32;
    public const int MaxPathConstraints = 64;
    private const long BackoffExecutions = 5_000;

    private readonly Dictionary<int, ComparisonSite> _sites = [];
    private readonly List<ComparisonSite> _siteOrder = [];

    public IReadOnlyCollection<ComparisonSite> Sites => _siteOrder;

    /// <summary>Records the outcomes of the comparisons of an execution.</summary>
    public void Observe(IReadOnlyList<CmpLogEntry> comparisons, CorpusEntry? entry)
    {
        var seen = new HashSet<int>();
        foreach (var comparison in comparisons)
        {
            if (!IsIntegerComparison(comparison))
                continue;

            if (!_sites.TryGetValue(comparison.Site, out var site))
            {
                site = new ComparisonSite(comparison.Site);
                _sites.Add(comparison.Site, site);
                _siteOrder.Add(site);
            }

            if (comparison.Result != 0)
            {
                site.SeenTrue = true;
            }
            else
            {
                site.SeenFalse = true;
            }

            if (seen.Add(comparison.Site))
            {
                site.Observations++;
                if (entry?.ReadLog is not null && (site.Entry is null || entry.Data.Length < site.Entry.Data.Length))
                {
                    site.Entry = entry;
                }
            }
        }
    }

    /// <summary>Returns the next stuck site to solve, if any.</summary>
    public ComparisonSite? GetStuckSite(long executions)
    {
        ComparisonSite? best = null;
        foreach (var site in _siteOrder)
        {
            if (!site.IsStuck || site.Observations < MinObservations || site.Entry is null || site.Attempts >= MaxAttempts || site.NextAttempt > executions)
                continue;

            if (best is null || site.Attempts < best.Attempts)
            {
                best = site;
            }
        }

        return best;
    }

    /// <summary>Delays the next attempt on a site that was not solved.</summary>
    public static void Backoff(ComparisonSite site, long executions)
    {
        site.Attempts++;
        site.NextAttempt = executions + (BackoffExecutions << site.Attempts);
    }

    public static bool IsIntegerComparison(in CmpLogEntry entry) => entry.IntegerSize > 0 && ToOperator(entry.Kind) is not null;

    public static ComparisonOperator? ToOperator(CmpKind kind) => kind switch
    {
        CmpKind.Equal => ComparisonOperator.Equal,
        CmpKind.NotEqual => ComparisonOperator.NotEqual,
        CmpKind.LessThan => ComparisonOperator.LessThan,
        CmpKind.LessThanOrEqual => ComparisonOperator.LessThanOrEqual,
        CmpKind.GreaterThan => ComparisonOperator.GreaterThan,
        CmpKind.GreaterThanOrEqual => ComparisonOperator.GreaterThanOrEqual,
        CmpKind.LessThanUnsigned => ComparisonOperator.LessThanUnsigned,
        CmpKind.LessThanOrEqualUnsigned => ComparisonOperator.LessThanOrEqualUnsigned,
        CmpKind.GreaterThanUnsigned => ComparisonOperator.GreaterThanUnsigned,
        CmpKind.GreaterThanOrEqualUnsigned => ComparisonOperator.GreaterThanOrEqualUnsigned,
        _ => null,
    };

    /// <summary>Indexes the integer comparisons of an execution by site and occurrence.</summary>
    public static Dictionary<ComparisonKey, CmpLogEntry> Index(IEnumerable<CmpLogEntry> comparisons)
    {
        var result = new Dictionary<ComparisonKey, CmpLogEntry>();
        var occurrences = new Dictionary<int, int>();
        foreach (var comparison in comparisons)
        {
            if (!IsIntegerComparison(comparison))
                continue;

            occurrences.TryGetValue(comparison.Site, out var occurrence);
            occurrences[comparison.Site] = occurrence + 1;
            result[new ComparisonKey(comparison.Site, occurrence)] = comparison;
        }

        return result;
    }

    /// <summary>
    /// Infers how the operands of the comparisons of <paramref name="input"/> depend on its integer fields.
    /// <paramref name="run"/> runs an input and returns its comparisons, or <see langword="null"/> if it crashed.
    /// Each field is tried with 2 other values: an operand that changes is a function of this field, which is checked
    /// to be affine.
    /// </summary>
    public static List<ComparisonModel> Infer(byte[] input, IReadOnlyList<FuzzInputRead> reads, IReadOnlyList<CmpLogEntry> baseline, Func<byte[], IReadOnlyList<CmpLogEntry>?> run, Random random)
        => Infer(input, reads, InputFields.GetIntegerFields(input, reads).Take(MaxFields), baseline, run, random);

    /// <summary>
    /// Same as <see cref="Infer(byte[], IReadOnlyList{FuzzInputRead}, IReadOnlyList{CmpLogEntry}, Func{byte[], IReadOnlyList{CmpLogEntry}?}, Random)"/>,
    /// trying only the given fields (see <see cref="SelectFields"/>).
    /// </summary>
    public static List<ComparisonModel> Infer(byte[] input, IReadOnlyList<FuzzInputRead> reads, IEnumerable<InputField> fields, IReadOnlyList<CmpLogEntry> baseline, Func<byte[], IReadOnlyList<CmpLogEntry>?> run, Random random)
    {
        var baselineIndex = Index(baseline);
        var dependencies = baselineIndex.ToDictionary(e => e.Key, _ => (Operand1: new List<OperandModel>(), Operand2: new List<OperandModel>()));
        foreach (var field in fields)
        {
            var probes = GetProbeValues(field, random);
            if (probes is null)
                continue;

            var results = new Dictionary<ComparisonKey, CmpLogEntry>?[2];
            for (var i = 0; i < 2; i++)
            {
                var candidate = InputFields.Apply(input, reads, new Dictionary<int, long> { [field.Index] = probes[i] });
                var comparisons = candidate is null ? null : run(candidate);
                results[i] = comparisons is null ? null : Index(comparisons);
            }

            if (results[0] is null || results[1] is null)
                continue;

            foreach (var (key, entry) in baselineIndex)
            {
                var found1 = results[0]!.TryGetValue(key, out var entry1);
                var found2 = results[1]!.TryGetValue(key, out var entry2);
                for (var operand = 0; operand < 2; operand++)
                {
                    // When the comparison is not reached with the new value (the field changes the path before it),
                    // there is no information: the operand is considered independent of the field. The comparisons on
                    // the path keep the field as it was, and the input is checked by running it anyway.
                    var y0 = GetOperand(entry, operand);
                    var changed1 = found1 && GetOperand(entry1, operand) != y0;
                    var changed2 = found2 && GetOperand(entry2, operand) != y0;
                    if (!changed1 && !changed2)
                        continue;

                    OperandModel model = found1 && found2
                        ? Fit(field, entry.IntegerSize * 8, [field.Value, probes[0], probes[1]], [y0, GetOperand(entry1, operand), GetOperand(entry2, operand)])
                        : new OperandModel.Opaque();
                    (operand == 0 ? dependencies[key].Operand1 : dependencies[key].Operand2).Add(model);
                }
            }
        }

        var result = new List<ComparisonModel>(baselineIndex.Count);
        foreach (var (key, entry) in baselineIndex)
        {
            var (operand1, operand2) = dependencies[key];
            result.Add(new ComparisonModel(key, entry, Combine(entry, 0, operand1), Combine(entry, 1, operand2)));
        }

        return result;
    }

    /// <summary>
    /// Returns at most <see cref="MaxFields"/> integer fields to try for the comparisons of <paramref name="site"/>: the
    /// fields whose value is an operand of one of these comparisons first (the operand is likely this field, unchanged),
    /// then the other fields in the order of the input. When the input has more fields than that (the bytes of a long
    /// text), the other bytes are left out: the first bytes of the text would be tried while the comparison is likely
    /// about another byte.
    /// </summary>
    public static List<InputField> SelectFields(ReadOnlySpan<byte> input, IReadOnlyList<FuzzInputRead> reads, IReadOnlyList<CmpLogEntry> baseline, int site)
    {
        var operands = new HashSet<ulong>();
        foreach (var comparison in baseline)
        {
            if (comparison.Site == site && IsIntegerComparison(comparison))
            {
                // Sign-extended to 64 bits too, like the values of the signed fields
                var width = comparison.IntegerSize * 8;
                for (var operand = 0; operand < 2; operand++)
                {
                    var value = GetOperand(comparison, operand);
                    operands.Add(value);
                    operands.Add(unchecked((ulong)BitVector.ToSigned(value, width)));
                }
            }
        }

        var fields = InputFields.GetIntegerFields(input, reads);
        var result = new List<InputField>(MaxFields);
        foreach (var matching in (ReadOnlySpan<bool>)[true, false])
        {
            foreach (var field in fields)
            {
                if (result.Count >= MaxFields)
                    return result;

                // Too many fields (a long text): the bytes that are not an operand are left out, trying the first ones
                // would cost executions for comparisons that are likely about other bytes
                if (IsOperand(field) == matching && (matching || fields.Count <= MaxFields || field.Width > 8))
                {
                    result.Add(field);
                }
            }
        }

        return result;

        bool IsOperand(InputField field)
        {
            // The operand may be extended to the width of the comparison (e.g. a byte compared as an int)
            var value = unchecked((ulong)field.Value) & BitVector.Mask(field.Width);
            return operands.Contains(value) || operands.Contains(unchecked((ulong)BitVector.ToSigned(value, field.Width)));
        }
    }

    /// <summary>
    /// Builds the problem to make <paramref name="target"/> go the other way. With <paramref name="includePath"/>,
    /// the comparisons on the same fields keep their outcome.
    /// </summary>
    public static SolverProblem? BuildProblem(ComparisonModel target, IReadOnlyList<ComparisonModel> comparisons, bool includePath)
    {
        if (!target.IsSolvable)
            return null;

        var problem = new SolverProblem();
        var fields = new Dictionary<int, InputField>();
        problem.Constraints.Add(ToConstraint(target, expected: target.Entry.Result == 0, fields));

        if (includePath)
        {
            // Add the comparisons that share a field with the constraints, until no more is added
            var candidates = comparisons.Where(c => c.Key != target.Key && c.IsSolvable).ToList();
            bool added;
            do
            {
                added = false;
                for (var i = 0; i < candidates.Count && problem.Constraints.Count <= MaxPathConstraints; i++)
                {
                    var comparison = candidates[i];
                    if (!comparison.Fields.Any(f => fields.ContainsKey(f.Index)))
                        continue;

                    problem.Constraints.Add(ToConstraint(comparison, expected: comparison.Entry.Result != 0, fields));
                    candidates.RemoveAt(i);
                    i--;
                    added = true;
                }
            }
            while (added);
        }

        foreach (var field in fields.Values.OrderBy(f => f.Index))
        {
            problem.Variables.Add(new SolverVariable(field.Index, field.Width)
            {
                CurrentValue = unchecked((ulong)field.Value) & BitVector.Mask(field.Width),
                Minimum = field.IsRange ? field.Read.Minimum : null,
                Maximum = field.IsRange ? field.Read.Maximum : null,
                Name = field.Read.Kind + "@" + field.Read.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return problem;
    }

    /// <summary>Returns the input with the values of the model, or <see langword="null"/> if they can't be written.</summary>
    public static byte[]? ApplyModel(byte[] input, IReadOnlyList<FuzzInputRead> reads, IReadOnlyDictionary<int, ulong> model)
    {
        var values = new Dictionary<int, long>();
        foreach (var (index, value) in model)
        {
            if (index < 0 || index >= reads.Count || !InputFields.TryGetIntegerType(reads[index].Kind, out var width, out var signed))
                return null;

            values[index] = signed ? BitVector.ToSigned(value, width) : unchecked((long)value);
        }

        return InputFields.Apply(input, reads, values);
    }

    private static SolverConstraint ToConstraint(ComparisonModel comparison, bool expected, Dictionary<int, InputField> fields)
    {
        var op = ToOperator(comparison.Entry.Kind)!.Value;
        if (!expected)
        {
            op = BitVector.Negate(op);
        }

        return new SolverConstraint(op, comparison.Width, ToTerm(comparison.Operand1, fields), ToTerm(comparison.Operand2, fields));
    }

    private static LinearTerm ToTerm(OperandModel model, Dictionary<int, InputField> fields)
    {
        switch (model)
        {
            case OperandModel.Constant constant:
                return LinearTerm.FromConstant(constant.Value);

            case OperandModel.Linear linear:
                fields.TryAdd(linear.Field.Index, linear.Field);
                return new LinearTerm(linear.Field.Index, linear.Coefficient, linear.Offset, linear.SignExtend);

            default:
                throw new InvalidOperationException("Opaque operands can't be solved");
        }
    }

    private static OperandModel Combine(in CmpLogEntry entry, int operand, List<OperandModel> dependencies)
    {
        // An operand that depends on several fields is not supported (yet)
        return dependencies.Count switch
        {
            0 => new OperandModel.Constant(GetOperand(entry, operand)),
            1 => dependencies[0],
            _ => new OperandModel.Opaque(),
        };
    }

    private static ulong GetOperand(in CmpLogEntry entry, int operand)
        => unchecked((ulong)(operand == 0 ? entry.Integer1 : entry.Integer2)) & BitVector.Mask(entry.IntegerSize * 8);

    /// <summary>Two values to try for a field: a neighbor (so the difference is odd, hence invertible) and a far value.</summary>
    private static long[]? GetProbeValues(InputField field, Random random)
    {
        var mask = BitVector.Mask(field.Width);
        long Wrap(long value) => field.Signed ? BitVector.ToSigned(unchecked((ulong)value) & mask, field.Width) : unchecked((long)(unchecked((ulong)value) & mask));

        if (field.IsRange)
        {
            var min = field.Read.Minimum;
            var max = field.Read.Maximum;
            if (min == max)
                return null;

            var neighbor = field.Value < max ? field.Value + 1 : field.Value - 1;
            var far = unchecked(min + (long)(random.NextInt64() % (long)Math.Min(unchecked((ulong)(max - min)), long.MaxValue)));
            if (far == field.Value || far == neighbor)
            {
                far = field.Value == min || neighbor == min ? max : min;
            }

            return far == field.Value || far == neighbor ? null : [neighbor, far];
        }

        if (field.Width == 8 && field.Value is >= 0 and < 0x80)
        {
            // A byte of text (likely): stay in ASCII, a change to another byte could make the UTF-8 invalid
            var neighbor = field.Value < 0x7F ? field.Value + 1 : field.Value - 1;
            var far = (field.Value + 0x20 + random.Next(0x40)) & 0x7F;
            if (far == field.Value || far == neighbor)
            {
                far = (far + 0x40) & 0x7F;
            }

            return [neighbor, far];
        }

        var next = Wrap(unchecked(field.Value + 1));
        var other = Wrap(unchecked(field.Value + 0x5A5A5A5A5A5A5A5BL + random.NextInt64()));
        if (other == field.Value || other == next)
        {
            other = Wrap(unchecked(field.Value - 7));
        }

        return [next, other];
    }

    /// <summary>Finds <c>y = a * extend(x) + b (mod 2^width)</c> going through the 3 points, trying both extensions.</summary>
    private static OperandModel Fit(InputField field, int width, long[] x, ulong[] y)
    {
        var mask = BitVector.Mask(width);
        foreach (var signExtend in (ReadOnlySpan<bool>)[field.Signed, !field.Signed])
        {
            var x0 = BitVector.Extend(unchecked((ulong)x[0]), field.Width, width, signExtend);
            var x1 = BitVector.Extend(unchecked((ulong)x[1]), field.Width, width, signExtend);
            var x2 = BitVector.Extend(unchecked((ulong)x[2]), field.Width, width, signExtend);
            var dx = unchecked(x1 - x0) & mask;
            if ((dx & 1) == 0)
                continue;

            var a = unchecked((y[1] - y[0]) * BitVector.Inverse(dx, width)) & mask;
            var b = unchecked(y[0] - (a * x0)) & mask;
            if ((unchecked((a * x2) + b) & mask) == (y[2] & mask))
                return new OperandModel.Linear(field, a, b, signExtend);
        }

        return new OperandModel.Opaque();
    }
}
