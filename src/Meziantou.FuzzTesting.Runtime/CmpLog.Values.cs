using System.Globalization;

namespace Meziantou.FuzzTesting.Runtime;

// Comparisons of values whose operators are methods of the framework (dates, GUIDs, versions, decimals, URIs). The
// operands are not integers on the stack, so the wrappers record them as they may be in the input: as text, in the
// usual formats, and as bytes (the ticks of a date, the 16 bytes of a GUID). They do nothing more than the comparison
// when the cmp log is disabled.
public static unsafe partial class CmpLog
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string DateTimeFormat = "yyyy-MM-ddTHH:mm:ss";

    // Operators. A class (Version) can be null: null is less than any value, as in its own operators.

    public static bool ValueEquality<T>(T? a, T? b, int site)
        where T : IEquatable<T>
    {
        var result = AreEqual(a, b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.Equal, result, site);
        return result;
    }

    public static bool ValueInequality<T>(T? a, T? b, int site)
        where T : IEquatable<T>
    {
        var result = !AreEqual(a, b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.NotEqual, result, site);
        return result;
    }

    public static bool ValueLessThan<T>(T? a, T? b, int site)
        where T : IComparable<T>
    {
        var result = Order(a, b) < 0;
        if (CanRecord(site)) RecordValues(a, b, CmpKind.LessThan, result, site);
        return result;
    }

    public static bool ValueLessThanOrEqual<T>(T? a, T? b, int site)
        where T : IComparable<T>
    {
        var result = Order(a, b) <= 0;
        if (CanRecord(site)) RecordValues(a, b, CmpKind.LessThanOrEqual, result, site);
        return result;
    }

    public static bool ValueGreaterThan<T>(T? a, T? b, int site)
        where T : IComparable<T>
    {
        var result = Order(a, b) > 0;
        if (CanRecord(site)) RecordValues(a, b, CmpKind.GreaterThan, result, site);
        return result;
    }

    public static bool ValueGreaterThanOrEqual<T>(T? a, T? b, int site)
        where T : IComparable<T>
    {
        var result = Order(a, b) >= 0;
        if (CanRecord(site)) RecordValues(a, b, CmpKind.GreaterThanOrEqual, result, site);
        return result;
    }

    // Instance methods: the instance of a value type is passed by reference

    public static bool ValueEquals<T>(in T a, T b, int site)
        where T : struct, IEquatable<T>
    {
        var result = a.Equals(b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.Equal, result, site);
        return result;
    }

    public static int ValueCompareTo<T>(in T a, T b, int site)
        where T : struct, IComparable<T>
    {
        var result = a.CompareTo(b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.LessThan, result < 0, site);
        return result;
    }

    public static bool ObjectValueEquals<T>(T a, T? b, int site)
        where T : class, IEquatable<T>
    {
        var result = a.Equals(b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.Equal, result, site);
        return result;
    }

    public static int ObjectValueCompareTo<T>(T a, T? b, int site)
        where T : class, IComparable<T>
    {
        var result = a.CompareTo(b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.LessThan, result < 0, site);
        return result;
    }

    public static bool UriEquality(Uri? a, Uri? b, int site)
    {
        var result = a == b;
        if (CanRecord(site)) String(a?.OriginalString, b?.OriginalString, site, CmpKind.Value, result);
        return result;
    }

    public static bool UriInequality(Uri? a, Uri? b, int site)
    {
        var result = a != b;
        if (CanRecord(site)) String(a?.OriginalString, b?.OriginalString, site, CmpKind.Value, result);
        return result;
    }

    /// <summary>The static <c>Compare</c> methods.</summary>
    public static int ValueCompare<T>(T a, T b, int site)
        where T : struct, IComparable<T>
    {
        var result = a.CompareTo(b);
        if (CanRecord(site)) RecordValues(a, b, CmpKind.LessThan, result < 0, site);
        return result;
    }

    /// <summary>
    /// Records a comparison of floating-point numbers (a branch or <c>ceq</c>/<c>clt</c>/<c>cgt</c>). A <c>float</c> is
    /// extended to a <c>double</c>, that has the same value.
    /// </summary>
    public static void CompareFloat(double operand1, double operand2, int site, int kind)
    {
        if (!CanRecord(site) || double.IsNaN(operand1) || double.IsNaN(operand2))
            return;

        var cmpKind = (CmpKind)kind;
        var result = cmpKind switch
        {
            CmpKind.Equal => operand1 == operand2,
            CmpKind.NotEqual => operand1 != operand2,
            CmpKind.LessThan or CmpKind.LessThanUnsigned => operand1 < operand2,
            CmpKind.LessThanOrEqual or CmpKind.LessThanOrEqualUnsigned => operand1 <= operand2,
            CmpKind.GreaterThan or CmpKind.GreaterThanUnsigned => operand1 > operand2,
            _ => operand1 >= operand2,
        };

        // The kinds of unsigned comparisons are the unordered ones for floating-point numbers: the same without NaN
        cmpKind = cmpKind switch
        {
            CmpKind.LessThanUnsigned => CmpKind.LessThan,
            CmpKind.LessThanOrEqualUnsigned => CmpKind.LessThanOrEqual,
            CmpKind.GreaterThanUnsigned => CmpKind.GreaterThan,
            CmpKind.GreaterThanOrEqualUnsigned => CmpKind.GreaterThanOrEqual,
            _ => cmpKind,
        };
        RecordValues(operand1, operand2, cmpKind, result, site);
    }

    private static bool AreEqual<T>(T? a, T? b)
        where T : IEquatable<T>
        => a is null ? b is null : a.Equals(b);

    private static int Order<T>(T? a, T? b)
        where T : IComparable<T>
    {
        if (a is null)
            return b is null ? 0 : -1;

        return a.CompareTo(b);
    }

    /// <summary>
    /// Records the operands of <c>a kind b</c>. An equality records each value replaced by the other one. For an order,
    /// the value next to the other one, on the side that changes the result: <c>expiration &lt; 2030-01-01</c> becomes
    /// false with 2030-01-02.
    /// </summary>
    private static void RecordValues<T>(T? a, T? b, CmpKind kind, bool result, int site)
    {
        if (a is null || b is null)
            return;

        var equality = kind is CmpKind.Equal or CmpKind.NotEqual;

        // a moves to the other side of b, and b to the other side of a
        var move = 0;
        if (!equality)
        {
            var isLess = result == (kind is CmpKind.LessThan or CmpKind.LessThanOrEqual);
            move = isLess ? 1 : -1;
        }

        try
        {
            switch (a, b)
            {
                case (Guid x, Guid y):
                    Memory(x.ToByteArray(), y.ToByteArray(), site, CmpKind.Value, result);
                    Text(x.ToString("D"), y.ToString("D"));
                    Text(x.ToString("N"), y.ToString("N"));
                    break;

                case (DateTime x, DateTime y):
                    Ticks(x.Ticks, y.Ticks);
                    Dates(x, y, x, y);
                    break;

                case (DateTimeOffset x, DateTimeOffset y):
                    // The text has the offset of the value: the other value is written with the same offset
                    Ticks(x.UtcTicks, y.UtcTicks);
                    Dates(x.DateTime, y.ToOffset(x.Offset).DateTime, x.ToOffset(y.Offset).DateTime, y.DateTime);
                    break;

                case (DateOnly x, DateOnly y):
                    Pair(x, y, static (value, days) => value.AddDays(days), static value => value.ToString(DateFormat, CultureInfo.InvariantCulture));
                    break;

                case (TimeOnly x, TimeOnly y):
                    Ticks(x.Ticks, y.Ticks);
                    Pair(x, y, static (value, minutes) => value.AddMinutes(minutes), static value => value.ToString("HH:mm", CultureInfo.InvariantCulture));
                    if (equality)
                    {
                        Text(x.ToString("HH:mm:ss", CultureInfo.InvariantCulture), y.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                    }

                    break;

                case (TimeSpan x, TimeSpan y):
                    Ticks(x.Ticks, y.Ticks);
                    Pair(x, y, static (value, seconds) => value + TimeSpan.FromSeconds(seconds), static value => value.ToString("c", CultureInfo.InvariantCulture));
                    break;

                case (decimal x, decimal y):
                    Pair(x, y, static (value, units) => value + units, static value => value.ToString(CultureInfo.InvariantCulture));
                    break;

                case (double x, double y):
                    FloatingPoint(x, y);
                    break;

                case (float x, float y):
                    FloatingPoint(x, y);
                    break;

                case (Half x, Half y):
                    FloatingPoint((double)x, (double)y);
                    break;

                case (System.Numerics.BigInteger x, System.Numerics.BigInteger y):
                    Pair(x, y, static (value, units) => value + units, static value => value.ToString(CultureInfo.InvariantCulture));
                    break;

                case (Int128 x, Int128 y):
                    Pair(x, y, static (value, units) => value + units, static value => value.ToString(CultureInfo.InvariantCulture));
                    break;

                case (UInt128 x, UInt128 y):
                    Pair(x, y, static (value, units) => units < 0 ? value - 1 : value + (uint)units, static value => value.ToString(CultureInfo.InvariantCulture));
                    break;

                case (Version x, Version y):
                    // The next version, or the version before all the ones with the same major number
                    Pair(x, y, static (value, major) => major == 0 ? value : major > 0 ? new Version(value.Major + 1, 0) : new Version(Math.Max(0, value.Major - 1), 0), static value => value.ToString());
                    break;

                default:
                    if (TryGetInteger(a, out var integerA, out var size) && TryGetInteger(b, out var integerB, out _) && Allocate(site) is var entry && entry is not null)
                    {
                        SetIntegers(entry, site, kind, integerA, integerB, size, result);
                    }

                    break;
            }
        }
        catch (Exception)
        {
            // Never change the behavior of the target (the date after DateTime.MaxValue)
        }

        void Ticks(long x, long y)
        {
            var entry = Allocate(site);
            if (entry is not null)
            {
                SetIntegers(entry, site, kind, x, y, 8, result);
            }
        }

        // As text, and as the 8 bytes of a double and the 4 bytes of a float (with the next values, for an order)
        void FloatingPoint(double x, double y)
        {
            Pair(x, y, static (value, units) => value + units, static value => value.ToString(CultureInfo.InvariantCulture));
            Bits(BitConverter.DoubleToInt64Bits(x), BitConverter.DoubleToInt64Bits(y), sizeof(double));
            if ((float)x == x && (float)y == y)
            {
                Bits(BitConverter.SingleToInt32Bits((float)x), BitConverter.SingleToInt32Bits((float)y), sizeof(float));
            }
        }

        void Bits(long x, long y, byte size)
        {
            var entry = x == y ? null : Allocate(site);
            if (entry is not null)
            {
                SetIntegers(entry, site, CmpKind.Value, x, y, size, result);
            }
        }

        void Text(string from, string to)
        {
            if (from != to)
            {
                String(from, to, site, CmpKind.Value, result);
            }
        }

        // The dates alone change the order, whatever the format of the time is
        void Dates(DateTime x, DateTime yLikeX, DateTime xLikeY, DateTime y)
        {
            Text(x.ToString(DateFormat, CultureInfo.InvariantCulture), yLikeX.AddDays(move).ToString(DateFormat, CultureInfo.InvariantCulture));
            if (!equality || (x, yLikeX) != (xLikeY, y))
            {
                Text(y.ToString(DateFormat, CultureInfo.InvariantCulture), xLikeY.AddDays(-move).ToString(DateFormat, CultureInfo.InvariantCulture));
            }

            if (equality && (x.TimeOfDay != default || yLikeX.TimeOfDay != default))
            {
                Text(x.ToString(DateTimeFormat, CultureInfo.InvariantCulture), yLikeX.ToString(DateTimeFormat, CultureInfo.InvariantCulture));
            }
        }

        void Pair<TValue>(TValue x, TValue y, Func<TValue, int, TValue> add, Func<TValue, string> format)
        {
            if (equality)
            {
                // Input-to-state tries both directions
                Text(format(x), format(y));
                return;
            }

            Text(format(x), format(add(y, move)));
            Text(format(y), format(add(x, -move)));
        }
    }
}
