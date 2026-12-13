using System.Globalization;
using System.Net;
using System.Text;

namespace Meziantou.FuzzTesting.Runtime;

// More parse methods: spans and providers, Convert, Base64 and hexadecimal text, and constructors that parse a string.
// See CmpLog.Parsing.cs.
public static unsafe partial class CmpLog
{
    // Types that implement IParsable<T> and ISpanParsable<T>: the overloads without options

    public static T ParsableParse<T>(string s, IFormatProvider? provider, int site)
        where T : IParsable<T>
    {
        if (CanRecord(site)) RecordParsable<T>(s, null, provider, site);
        return T.Parse(s, provider);
    }

    public static T ParsableParse<T>(ReadOnlySpan<char> s, int site)
        where T : ISpanParsable<T>
    {
        if (CanRecord(site)) RecordParsable<T>(s.ToString(), null, null, site);
        return T.Parse(s, null);
    }

    public static T ParsableParse<T>(ReadOnlySpan<char> s, IFormatProvider? provider, int site)
        where T : ISpanParsable<T>
    {
        if (CanRecord(site)) RecordParsable<T>(s.ToString(), null, provider, site);
        return T.Parse(s, provider);
    }

    public static bool ParsableTryParse<T>(string? s, IFormatProvider? provider, out T result, int site)
        where T : IParsable<T>
    {
        var ok = T.TryParse(s, provider, out result!);
        if (!ok && CanRecord(site)) RecordParsable<T>(s, ok, provider, site);
        return ok;
    }

    public static bool ParsableTryParse<T>(ReadOnlySpan<char> s, out T result, int site)
        where T : ISpanParsable<T>
    {
        var ok = T.TryParse(s, null, out result!);
        if (!ok && CanRecord(site)) RecordParsable<T>(s.ToString(), ok, null, site);
        return ok;
    }

    public static bool ParsableTryParse<T>(ReadOnlySpan<char> s, IFormatProvider? provider, out T result, int site)
        where T : ISpanParsable<T>
    {
        var ok = T.TryParse(s, provider, out result!);
        if (!ok && CanRecord(site)) RecordParsable<T>(s.ToString(), ok, provider, site);
        return ok;
    }

    private static void RecordParsable<T>(string? input, bool? ok, IFormatProvider? provider, int site)
        where T : IParsable<T>
        => RecordParse(input, ok, provider, static (v, provider) => T.TryParse(v, provider, out _), GetCandidates(typeof(T), provider), site);

    private static string?[] GetCandidates(Type type, IFormatProvider? provider)
    {
        if (type == typeof(DateTime))
            return DateTimeCandidates(null, provider);

        if (type == typeof(DateTimeOffset))
            return DateTimeOffsetCandidates(null, provider);

        if (type == typeof(DateOnly))
            return DateOnlyCandidates(null, provider);

        if (type == typeof(TimeOnly))
            return TimeOnlyCandidates(null, provider);

        if (type == typeof(TimeSpan))
            return TimeSpanCandidates(null, provider);

        if (type == typeof(Guid))
            return GuidCandidates(null);

        if (type == typeof(bool))
            return ["true", "false"];

        return type == typeof(IPAddress) ? ["127.0.0.1", "::1"] : [];
    }

    public static bool VersionTryParseChars(ReadOnlySpan<char> input, out Version? result, int site)
    {
        var ok = Version.TryParse(input, out result);
        if (!ok && CanRecord(site)) RecordParse(input.ToString(), ok, v => Version.TryParse(v, out _), ["1.0", "1.2.3.4"], site);
        return ok;
    }

    public static Version VersionParseChars(ReadOnlySpan<char> input, int site)
    {
        if (CanRecord(site)) RecordParse(input.ToString(), null, v => Version.TryParse(v, out _), ["1.0", "1.2.3.4"], site);
        return Version.Parse(input);
    }

    // Dates with styles

    public static DateTime DateTimeParseStyles(string s, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTime(s, null, null, provider, styles, site);
        return DateTime.Parse(s, provider, styles);
    }

    public static DateTime DateTimeParseChars(ReadOnlySpan<char> s, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTime(s.ToString(), null, null, provider, styles, site);
        return DateTime.Parse(s, provider, styles);
    }

    public static bool DateTimeTryParseChars(ReadOnlySpan<char> s, IFormatProvider? provider, DateTimeStyles styles, out DateTime result, int site)
    {
        var ok = DateTime.TryParse(s, provider, styles, out result);
        if (!ok && CanRecord(site)) RecordDateTime(s.ToString(), ok, null, provider, styles, site);
        return ok;
    }

    public static DateTime DateTimeParseExactChars(ReadOnlySpan<char> s, ReadOnlySpan<char> format, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTime(s.ToString(), null, format.ToString(), provider, styles, site);
        return DateTime.ParseExact(s, format, provider, styles);
    }

    public static bool DateTimeTryParseExactChars(ReadOnlySpan<char> s, ReadOnlySpan<char> format, IFormatProvider? provider, DateTimeStyles styles, out DateTime result, int site)
    {
        var ok = DateTime.TryParseExact(s, format, provider, styles, out result);
        if (!ok && CanRecord(site)) RecordDateTime(s.ToString(), ok, format.ToString(), provider, styles, site);
        return ok;
    }

    private static void RecordDateTime(string? s, bool? ok, string? format, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        try
        {
            RecordParse(
                s,
                ok,
                (format, provider, styles),
                static (v, state) => state.format is null ? DateTime.TryParse(v, state.provider, state.styles, out _) : DateTime.TryParseExact(v, state.format, state.provider, state.styles, out _),
                DateTimeCandidates(format is null ? null : [format], provider),
                site);
        }
        catch (Exception)
        {
            // Invalid format: the original method reports it
        }
    }

    public static DateTimeOffset DateTimeOffsetParseStyles(string s, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTimeOffset(s, null, null, provider, styles, site);
        return DateTimeOffset.Parse(s, provider, styles);
    }

    public static DateTimeOffset DateTimeOffsetParseChars(ReadOnlySpan<char> s, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTimeOffset(s.ToString(), null, null, provider, styles, site);
        return DateTimeOffset.Parse(s, provider, styles);
    }

    public static bool DateTimeOffsetTryParseChars(ReadOnlySpan<char> s, IFormatProvider? provider, DateTimeStyles styles, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParse(s, provider, styles, out result);
        if (!ok && CanRecord(site)) RecordDateTimeOffset(s.ToString(), ok, null, provider, styles, site);
        return ok;
    }

    public static DateTimeOffset DateTimeOffsetParseExactChars(ReadOnlySpan<char> s, ReadOnlySpan<char> format, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordDateTimeOffset(s.ToString(), null, format.ToString(), provider, styles, site);
        return DateTimeOffset.ParseExact(s, format, provider, styles);
    }

    public static bool DateTimeOffsetTryParseExactChars(ReadOnlySpan<char> s, ReadOnlySpan<char> format, IFormatProvider? provider, DateTimeStyles styles, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParseExact(s, format, provider, styles, out result);
        if (!ok && CanRecord(site)) RecordDateTimeOffset(s.ToString(), ok, format.ToString(), provider, styles, site);
        return ok;
    }

    private static void RecordDateTimeOffset(string? s, bool? ok, string? format, IFormatProvider? provider, DateTimeStyles styles, int site)
    {
        try
        {
            RecordParse(
                s,
                ok,
                (format, provider, styles),
                static (v, state) => state.format is null ? DateTimeOffset.TryParse(v, state.provider, state.styles, out _) : DateTimeOffset.TryParseExact(v, state.format, state.provider, state.styles, out _),
                DateTimeOffsetCandidates(format is null ? null : [format], provider),
                site);
        }
        catch (Exception)
        {
            // Invalid format: the original method reports it
        }
    }

    // Convert: a null string is a valid value (0)

    public static byte ConvertToByte(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<byte>(value, null, null, null, site);
        return Convert.ToByte(value);
    }

    public static byte ConvertToByteProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<byte>(value, null, null, provider, site);
        return Convert.ToByte(value, provider);
    }

    public static byte ConvertToByteBase(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(byte) * 8, site);
        return Convert.ToByte(value, fromBase);
    }

    public static sbyte ConvertToSByte(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<sbyte>(value, null, null, null, site);
        return Convert.ToSByte(value);
    }

    public static sbyte ConvertToSByteProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<sbyte>(value, null, null, provider, site);
        return Convert.ToSByte(value!, provider);
    }

    public static sbyte ConvertToSByteBase(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(sbyte) * 8, site);
        return Convert.ToSByte(value, fromBase);
    }

    public static short ConvertToInt16(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<short>(value, null, null, null, site);
        return Convert.ToInt16(value);
    }

    public static short ConvertToInt16Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<short>(value, null, null, provider, site);
        return Convert.ToInt16(value, provider);
    }

    public static short ConvertToInt16Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(short) * 8, site);
        return Convert.ToInt16(value, fromBase);
    }

    public static ushort ConvertToUInt16(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<ushort>(value, null, null, null, site);
        return Convert.ToUInt16(value);
    }

    public static ushort ConvertToUInt16Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<ushort>(value, null, null, provider, site);
        return Convert.ToUInt16(value, provider);
    }

    public static ushort ConvertToUInt16Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(ushort) * 8, site);
        return Convert.ToUInt16(value, fromBase);
    }

    public static int ConvertToInt32(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<int>(value, null, null, null, site);
        return Convert.ToInt32(value);
    }

    public static int ConvertToInt32Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<int>(value, null, null, provider, site);
        return Convert.ToInt32(value, provider);
    }

    public static int ConvertToInt32Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(int) * 8, site);
        return Convert.ToInt32(value, fromBase);
    }

    public static uint ConvertToUInt32(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<uint>(value, null, null, null, site);
        return Convert.ToUInt32(value);
    }

    public static uint ConvertToUInt32Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<uint>(value, null, null, provider, site);
        return Convert.ToUInt32(value, provider);
    }

    public static uint ConvertToUInt32Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(uint) * 8, site);
        return Convert.ToUInt32(value, fromBase);
    }

    public static long ConvertToInt64(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<long>(value, null, null, null, site);
        return Convert.ToInt64(value);
    }

    public static long ConvertToInt64Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<long>(value, null, null, provider, site);
        return Convert.ToInt64(value, provider);
    }

    public static long ConvertToInt64Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(long) * 8, site);
        return Convert.ToInt64(value, fromBase);
    }

    public static ulong ConvertToUInt64(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<ulong>(value, null, null, null, site);
        return Convert.ToUInt64(value);
    }

    public static ulong ConvertToUInt64Provider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<ulong>(value, null, null, provider, site);
        return Convert.ToUInt64(value, provider);
    }

    public static ulong ConvertToUInt64Base(string? value, int fromBase, int site)
    {
        if (CanRecord(site)) RecordBase(value, fromBase, sizeof(ulong) * 8, site);
        return Convert.ToUInt64(value, fromBase);
    }

    public static float ConvertToSingle(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<float>(value, null, null, null, site);
        return Convert.ToSingle(value);
    }

    public static float ConvertToSingleProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<float>(value, null, null, provider, site);
        return Convert.ToSingle(value, provider);
    }

    public static double ConvertToDouble(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<double>(value, null, null, null, site);
        return Convert.ToDouble(value);
    }

    public static double ConvertToDoubleProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<double>(value, null, null, provider, site);
        return Convert.ToDouble(value, provider);
    }

    public static decimal ConvertToDecimal(string? value, int site)
    {
        if (CanRecord(site)) RecordNumber<decimal>(value, null, null, null, site);
        return Convert.ToDecimal(value);
    }

    public static decimal ConvertToDecimalProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordNumber<decimal>(value, null, null, provider, site);
        return Convert.ToDecimal(value, provider);
    }

    public static bool ConvertToBoolean(string? value, int site)
    {
        if (CanRecord(site)) RecordParse(value, null, v => bool.TryParse(v, out _), ["true", "false"], site);
        return Convert.ToBoolean(value);
    }

    public static DateTime ConvertToDateTime(string? value, int site)
    {
        if (CanRecord(site)) RecordDateTime(value, null, null, null, DateTimeStyles.None, site);
        return Convert.ToDateTime(value);
    }

    public static DateTime ConvertToDateTimeProvider(string? value, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordDateTime(value, null, null, provider, DateTimeStyles.None, site);
        return Convert.ToDateTime(value, provider);
    }

    // Convert.ToXXX(text, fromBase): the digits of the base, with an optional prefix for hexadecimal
    private static void RecordBase(string? value, int fromBase, int bits, int site)
        => RecordParse(value, null, (fromBase, bits), static (v, state) => IsNumber(v, state.fromBase, state.bits), ["1", "0", "10"], site);

    private static bool IsNumber(string value, int fromBase, int bits)
    {
        var digits = value.AsSpan();
        if (fromBase == 16 && digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            digits = digits[2..];
        }

        var bitsPerDigit = fromBase switch { 2 => 1, 8 => 3, _ => 4 };
        if (digits.IsEmpty || digits.Length * bitsPerDigit > bits + bitsPerDigit)
            return false;

        foreach (var c in digits)
        {
            if (!char.IsAsciiHexDigit(c) || Convert.ToInt32(c.ToString(), 16) >= fromBase)
                return false;
        }

        return true;
    }

    // Base64 and hexadecimal: the candidates keep the valid characters of the text, so most of the payload stays

    public static byte[] ConvertFromBase64String(string s, int site)
    {
        if (CanRecord(site)) RecordBase64(s, null, site);
        return Convert.FromBase64String(s);
    }

    public static bool ConvertTryFromBase64String(string s, Span<byte> bytes, out int bytesWritten, int site)
    {
        var ok = Convert.TryFromBase64String(s, bytes, out bytesWritten);
        if (!ok && CanRecord(site)) RecordBase64(s, null, site);
        return ok;
    }

    public static bool ConvertTryFromBase64Chars(ReadOnlySpan<char> chars, Span<byte> bytes, out int bytesWritten, int site)
    {
        var ok = Convert.TryFromBase64Chars(chars, bytes, out bytesWritten);
        if (!ok && CanRecord(site)) RecordBase64(chars.ToString(), null, site);
        return ok;
    }

    public static byte[] ConvertFromHexString(string s, int site)
    {
        if (CanRecord(site)) RecordHex(s, site);
        return Convert.FromHexString(s);
    }

    public static byte[] ConvertFromHexStringChars(ReadOnlySpan<char> chars, int site)
    {
        if (CanRecord(site)) RecordHex(chars.ToString(), site);
        return Convert.FromHexString(chars);
    }

    private static void RecordBase64(string? text, bool? ok, int site)
        => RecordParse(text, ok, 0, static (v, _) => Convert.TryFromBase64String(v, new byte[v.Length], out _), [Encode(text, static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/', 4, 'A'), "AAAA"], site);

    private static void RecordHex(string? text, int site)
        => RecordParse(text, null, 0, static (v, _) => v.Length % 2 == 0 && v.All(char.IsAsciiHexDigit), [Encode(text, char.IsAsciiHexDigit, 2, '0'), "00"], site);

    /// <summary>The valid characters of the text, padded to a multiple of <paramref name="blockLength"/>.</summary>
    private static string? Encode(string? text, Func<char, bool> isValid, int blockLength, char padding)
    {
        if (string.IsNullOrEmpty(text) || text.Length > CmpLogEntry.MaxOperandLength)
            return null;

        var result = new StringBuilder(text.Length + blockLength);
        foreach (var c in text)
        {
            if (isValid(c))
            {
                result.Append(c);
            }
        }

        while (result.Length == 0 || result.Length % blockLength != 0)
        {
            result.Append(padding);
        }

        return result.ToString();
    }

    // Constructors ("new Guid(text)"): the wrapper returns the new object

    public static Guid NewGuid(string g, int site)
    {
        if (CanRecord(site)) RecordParse(g, null, v => Guid.TryParse(v, out _), GuidCandidates(null), site);
        return new Guid(g);
    }

    public static Version NewVersion(string version, int site)
    {
        if (CanRecord(site)) RecordParse(version, null, v => Version.TryParse(v, out _), ["1.0", "1.2.3.4"], site);
        return new Version(version);
    }

    public static Uri NewUri(string uriString, int site)
    {
        if (CanRecord(site)) RecordParse(uriString, null, v => Uri.TryCreate(v, UriKind.Absolute, out _), ["https://example.com/a"], site);
        return new Uri(uriString);
    }

    public static Uri NewUriKind(string uriString, UriKind uriKind, int site)
    {
        if (CanRecord(site)) RecordParse(uriString, null, uriKind, static (v, state) => Uri.TryCreate(v, state, out _), ["https://example.com/a", "/a"], site);
        return new Uri(uriString, uriKind);
    }
}
