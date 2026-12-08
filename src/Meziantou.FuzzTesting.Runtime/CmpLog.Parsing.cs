using System.Globalization;
using System.Net;

namespace Meziantou.FuzzTesting.Runtime;

// Parse methods (dates, times, GUIDs, numbers, versions, IP addresses, URIs). A failed parse has no operand to replace:
// the wrappers format sample values (with the format of ParseExact), check that they parse with the same arguments,
// and record each one as an edit of the input, like the regex hooks. Parse methods that throw are checked with the
// matching TryParse before the call.
public static partial class CmpLog
{
    private const int MaxParseCandidates = 2;

    private static readonly DateTime SampleDate1 = new(2024, 1, 2, 3, 4, 5, 6, DateTimeKind.Unspecified);
    private static readonly DateTime SampleDate2 = new(1999, 12, 31, 23, 59, 59, DateTimeKind.Utc);
    private static readonly Guid SampleGuid = new("00112233-4455-6677-8899-aabbccddeeff");

    // DateTime

    public static DateTime DateTimeParse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => DateTime.TryParse(v, out _), DateTimeCandidates(null, null), site);
        return DateTime.Parse(s);
    }

    public static DateTime DateTimeParseProvider(string s, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, provider, static (v, state) => DateTime.TryParse(v, state, DateTimeStyles.None, out _), DateTimeCandidates(null, provider), site);
        return DateTime.Parse(s, provider);
    }

    public static bool DateTimeTryParse(string? s, out DateTime result, int site)
    {
        var ok = DateTime.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => DateTime.TryParse(v, out _), DateTimeCandidates(null, null), site);
        return ok;
    }

    public static bool DateTimeTryParseStyles(string? s, IFormatProvider? provider, DateTimeStyles styles, out DateTime result, int site)
    {
        var ok = DateTime.TryParse(s, provider, styles, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (provider, styles), static (v, state) => DateTime.TryParse(v, state.provider, state.styles, out _), DateTimeCandidates(null, provider), site);
        return ok;
    }

    public static DateTime DateTimeParseExact(string s, string format, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, (format, provider), static (v, state) => DateTime.TryParseExact(v, state.format, state.provider, DateTimeStyles.None, out _), DateTimeCandidates([format], provider), site);
        return DateTime.ParseExact(s, format, provider);
    }

    public static DateTime DateTimeParseExactStyles(string s, string format, IFormatProvider? provider, DateTimeStyles style, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, (format, provider, style), static (v, state) => DateTime.TryParseExact(v, state.format, state.provider, state.style, out _), DateTimeCandidates([format], provider), site);
        return DateTime.ParseExact(s, format, provider, style);
    }

    public static bool DateTimeTryParseExact(string? s, string? format, IFormatProvider? provider, DateTimeStyles style, out DateTime result, int site)
    {
        var ok = DateTime.TryParseExact(s, format, provider, style, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (format, provider, style), static (v, state) => DateTime.TryParseExact(v, state.format, state.provider, state.style, out _), DateTimeCandidates([format], provider), site);
        return ok;
    }

    public static bool DateTimeTryParseExactFormats(string? s, string?[]? formats, IFormatProvider? provider, DateTimeStyles style, out DateTime result, int site)
    {
        var ok = DateTime.TryParseExact(s, formats, provider, style, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (formats, provider, style), static (v, state) => DateTime.TryParseExact(v, state.formats, state.provider, state.style, out _), DateTimeCandidates(formats, provider), site);
        return ok;
    }

    // DateTimeOffset

    public static DateTimeOffset DateTimeOffsetParse(string input, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, v => DateTimeOffset.TryParse(v, out _), DateTimeOffsetCandidates(null, null), site);
        return DateTimeOffset.Parse(input);
    }

    public static DateTimeOffset DateTimeOffsetParseProvider(string input, IFormatProvider? formatProvider, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, formatProvider, static (v, state) => DateTimeOffset.TryParse(v, state, DateTimeStyles.None, out _), DateTimeOffsetCandidates(null, formatProvider), site);
        return DateTimeOffset.Parse(input, formatProvider);
    }

    public static bool DateTimeOffsetTryParse(string? input, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParse(input, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, v => DateTimeOffset.TryParse(v, out _), DateTimeOffsetCandidates(null, null), site);
        return ok;
    }

    public static bool DateTimeOffsetTryParseStyles(string? input, IFormatProvider? formatProvider, DateTimeStyles styles, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParse(input, formatProvider, styles, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, (formatProvider, styles), static (v, state) => DateTimeOffset.TryParse(v, state.formatProvider, state.styles, out _), DateTimeOffsetCandidates(null, formatProvider), site);
        return ok;
    }

    public static DateTimeOffset DateTimeOffsetParseExact(string input, string format, IFormatProvider? formatProvider, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, (format, formatProvider), static (v, state) => DateTimeOffset.TryParseExact(v, state.format, state.formatProvider, DateTimeStyles.None, out _), DateTimeOffsetCandidates([format], formatProvider), site);
        return DateTimeOffset.ParseExact(input, format, formatProvider);
    }

    public static DateTimeOffset DateTimeOffsetParseExactStyles(string input, string format, IFormatProvider? formatProvider, DateTimeStyles styles, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, (format, formatProvider, styles), static (v, state) => DateTimeOffset.TryParseExact(v, state.format, state.formatProvider, state.styles, out _), DateTimeOffsetCandidates([format], formatProvider), site);
        return DateTimeOffset.ParseExact(input, format, formatProvider, styles);
    }

    public static bool DateTimeOffsetTryParseExact(string? input, string? format, IFormatProvider? formatProvider, DateTimeStyles styles, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParseExact(input, format, formatProvider, styles, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, (format, formatProvider, styles), static (v, state) => DateTimeOffset.TryParseExact(v, state.format, state.formatProvider, state.styles, out _), DateTimeOffsetCandidates([format], formatProvider), site);
        return ok;
    }

    public static bool DateTimeOffsetTryParseExactFormats(string? input, string?[]? formats, IFormatProvider? formatProvider, DateTimeStyles styles, out DateTimeOffset result, int site)
    {
        var ok = DateTimeOffset.TryParseExact(input, formats, formatProvider, styles, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, (formats, formatProvider, styles), static (v, state) => DateTimeOffset.TryParseExact(v, state.formats, state.formatProvider, state.styles, out _), DateTimeOffsetCandidates(formats, formatProvider), site);
        return ok;
    }

    // DateOnly, TimeOnly

    public static DateOnly DateOnlyParse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => DateOnly.TryParse(v, out _), DateOnlyCandidates(null, null), site);
        return DateOnly.Parse(s);
    }

    public static bool DateOnlyTryParse(string? s, out DateOnly result, int site)
    {
        var ok = DateOnly.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => DateOnly.TryParse(v, out _), DateOnlyCandidates(null, null), site);
        return ok;
    }

    public static DateOnly DateOnlyParseExact(string s, string format, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, format, static (v, state) => DateOnly.TryParseExact(v, state, out _), DateOnlyCandidates(format, null), site);
        return DateOnly.ParseExact(s, format);
    }

    public static bool DateOnlyTryParseExact(string? s, string? format, out DateOnly result, int site)
    {
        var ok = DateOnly.TryParseExact(s, format, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, format, static (v, state) => DateOnly.TryParseExact(v, state, out _), DateOnlyCandidates(format, null), site);
        return ok;
    }

    public static bool DateOnlyTryParseExactStyles(string? s, string? format, IFormatProvider? provider, DateTimeStyles style, out DateOnly result, int site)
    {
        var ok = DateOnly.TryParseExact(s, format, provider, style, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (format, provider, style), static (v, state) => DateOnly.TryParseExact(v, state.format, state.provider, state.style, out _), DateOnlyCandidates(format, provider), site);
        return ok;
    }

    public static TimeOnly TimeOnlyParse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => TimeOnly.TryParse(v, out _), TimeOnlyCandidates(null, null), site);
        return TimeOnly.Parse(s);
    }

    public static bool TimeOnlyTryParse(string? s, out TimeOnly result, int site)
    {
        var ok = TimeOnly.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => TimeOnly.TryParse(v, out _), TimeOnlyCandidates(null, null), site);
        return ok;
    }

    public static TimeOnly TimeOnlyParseExact(string s, string format, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, format, static (v, state) => TimeOnly.TryParseExact(v, state, out _), TimeOnlyCandidates(format, null), site);
        return TimeOnly.ParseExact(s, format);
    }

    public static bool TimeOnlyTryParseExact(string? s, string? format, out TimeOnly result, int site)
    {
        var ok = TimeOnly.TryParseExact(s, format, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, format, static (v, state) => TimeOnly.TryParseExact(v, state, out _), TimeOnlyCandidates(format, null), site);
        return ok;
    }

    // TimeSpan

    public static TimeSpan TimeSpanParse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => TimeSpan.TryParse(v, out _), TimeSpanCandidates(null, null), site);
        return TimeSpan.Parse(s);
    }

    public static bool TimeSpanTryParse(string? s, out TimeSpan result, int site)
    {
        var ok = TimeSpan.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => TimeSpan.TryParse(v, out _), TimeSpanCandidates(null, null), site);
        return ok;
    }

    public static TimeSpan TimeSpanParseExact(string input, string format, IFormatProvider? formatProvider, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, (format, formatProvider), static (v, state) => TimeSpan.TryParseExact(v, state.format, state.formatProvider, out _), TimeSpanCandidates(format, formatProvider), site);
        return TimeSpan.ParseExact(input, format, formatProvider);
    }

    public static bool TimeSpanTryParseExact(string? input, string? format, IFormatProvider? formatProvider, out TimeSpan result, int site)
    {
        var ok = TimeSpan.TryParseExact(input, format, formatProvider, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, (format, formatProvider), static (v, state) => TimeSpan.TryParseExact(v, state.format, state.formatProvider, out _), TimeSpanCandidates(format, formatProvider), site);
        return ok;
    }

    // Guid

    public static Guid GuidParse(string input, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, v => Guid.TryParse(v, out _), GuidCandidates(null), site);
        return Guid.Parse(input);
    }

    public static bool GuidTryParse(string? input, out Guid result, int site)
    {
        var ok = Guid.TryParse(input, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, v => Guid.TryParse(v, out _), GuidCandidates(null), site);
        return ok;
    }

    public static Guid GuidParseExact(string input, string format, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, format, static (v, state) => Guid.TryParseExact(v, state, out _), GuidCandidates(format), site);
        return Guid.ParseExact(input, format);
    }

    public static bool GuidTryParseExact(string? input, string? format, out Guid result, int site)
    {
        var ok = Guid.TryParseExact(input, format, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, format, static (v, state) => Guid.TryParseExact(v, state, out _), GuidCandidates(format), site);
        return ok;
    }

    // Boolean, Version, IPAddress, Uri

    public static bool BooleanParse(string value, int site)
    {
        if (CanRecord(site)) RecordParse(value, null, v => bool.TryParse(v, out _), ["true", "false"], site);
        return bool.Parse(value);
    }

    public static bool BooleanTryParse(string? value, out bool result, int site)
    {
        var ok = bool.TryParse(value, out result);
        if (!ok && CanRecord(site)) RecordParse(value, ok, v => bool.TryParse(v, out _), ["true", "false"], site);
        return ok;
    }

    public static Version VersionParse(string input, int site)
    {
        if (CanRecord(site)) RecordParse(input, null, v => Version.TryParse(v, out _), ["1.0", "1.2.3.4"], site);
        return Version.Parse(input);
    }

    public static bool VersionTryParse(string? input, out Version? result, int site)
    {
        var ok = Version.TryParse(input, out result);
        if (!ok && CanRecord(site)) RecordParse(input, ok, v => Version.TryParse(v, out _), ["1.0", "1.2.3.4"], site);
        return ok;
    }

    public static IPAddress IPAddressParse(string ipString, int site)
    {
        if (CanRecord(site)) RecordParse(ipString, null, v => IPAddress.TryParse(v, out _), ["127.0.0.1", "::1"], site);
        return IPAddress.Parse(ipString);
    }

    public static bool IPAddressTryParse(string? ipString, out IPAddress? address, int site)
    {
        var ok = IPAddress.TryParse(ipString, out address);
        if (!ok && CanRecord(site)) RecordParse(ipString, ok, v => IPAddress.TryParse(v, out _), ["127.0.0.1", "::1"], site);
        return ok;
    }

    public static bool UriTryCreate(string? uriString, UriKind uriKind, out Uri? result, int site)
    {
        var ok = Uri.TryCreate(uriString, uriKind, out result);
        if (!ok && CanRecord(site)) RecordParse(uriString, ok, uriKind, static (v, state) => Uri.TryCreate(v, state, out _), ["https://example.com/a", "/a"], site);
        return ok;
    }

    // Numbers: a later comparison of the value is solved by input-to-state, but only once the text parses

    public static int Int32Parse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => int.TryParse(v, out _), ["1", "0", "-1"], site);
        return int.Parse(s);
    }

    public static int Int32ParseProvider(string s, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, provider, static (v, state) => int.TryParse(v, NumberStyles.Integer, state, out _), ["1", "0", "-1"], site);
        return int.Parse(s, provider);
    }

    public static bool Int32TryParse(string? s, out int result, int site)
    {
        var ok = int.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => int.TryParse(v, out _), ["1", "0", "-1"], site);
        return ok;
    }

    public static bool Int32TryParseStyles(string? s, NumberStyles style, IFormatProvider? provider, out int result, int site)
    {
        var ok = int.TryParse(s, style, provider, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (provider, style), static (v, state) => int.TryParse(v, state.style, state.provider, out _), ["1", "0", "-1", "1A"], site);
        return ok;
    }

    public static long Int64Parse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => long.TryParse(v, out _), ["1", "0", "-1"], site);
        return long.Parse(s);
    }

    public static long Int64ParseProvider(string s, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, provider, static (v, state) => long.TryParse(v, NumberStyles.Integer, state, out _), ["1", "0", "-1"], site);
        return long.Parse(s, provider);
    }

    public static bool Int64TryParse(string? s, out long result, int site)
    {
        var ok = long.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => long.TryParse(v, out _), ["1", "0", "-1"], site);
        return ok;
    }

    public static bool Int64TryParseStyles(string? s, NumberStyles style, IFormatProvider? provider, out long result, int site)
    {
        var ok = long.TryParse(s, style, provider, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (provider, style), static (v, state) => long.TryParse(v, state.style, state.provider, out _), ["1", "0", "-1", "1A"], site);
        return ok;
    }

    public static double DoubleParse(string s, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, v => double.TryParse(v, out _), DoubleCandidates(null), site);
        return double.Parse(s);
    }

    public static double DoubleParseProvider(string s, IFormatProvider? provider, int site)
    {
        if (CanRecord(site)) RecordParse(s, null, provider, static (v, state) => double.TryParse(v, NumberStyles.Float | NumberStyles.AllowThousands, state, out _), DoubleCandidates(provider), site);
        return double.Parse(s, provider);
    }

    public static bool DoubleTryParse(string? s, out double result, int site)
    {
        var ok = double.TryParse(s, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, v => double.TryParse(v, out _), DoubleCandidates(null), site);
        return ok;
    }

    public static bool DoubleTryParseStyles(string? s, NumberStyles style, IFormatProvider? provider, out double result, int site)
    {
        var ok = double.TryParse(s, style, provider, out result);
        if (!ok && CanRecord(site)) RecordParse(s, ok, (provider, style), static (v, state) => double.TryParse(v, state.style, state.provider, out _), DoubleCandidates(provider), site);
        return ok;
    }

    /// <summary>
    /// Records candidates that parse as edits of <paramref name="input"/>. <paramref name="ok"/> is the result of the
    /// parse, or <see langword="null"/> for a method that throws (then the input is checked first).
    /// </summary>
    private static void RecordParse(string? input, bool? ok, Func<string, bool> isValid, string?[] candidates, int site)
        => RecordParse(input, ok, isValid, static (value, isValid) => isValid(value), candidates, site);

    // The arguments of the parse method are passed as state to a static lambda: a lambda that captures a parameter
    // allocates its closure when the wrapper starts, even when the cmp log is disabled.
    private static void RecordParse<TState>(string? input, bool? ok, TState state, Func<string, TState, bool> isValid, string?[] candidates, int site)
    {
        if (input is null)
            return;

        try
        {
            if (ok ?? isValid(input, state))
                return;

            var recorded = 0;
            foreach (var candidate in candidates)
            {
                if (candidate is null || candidate == input || !isValid(candidate, state))
                    continue;

                if (!TryGetEdit(input, candidate, out var from, out var to))
                    continue;

                String(from, to, site, CmpKind.Parse, result: false);
                if (++recorded >= MaxParseCandidates)
                    break;
            }
        }
        catch (Exception)
        {
            // Never change the behavior of the target (an invalid format or provider: the parse method reports it)
        }
    }

    private static string?[] DateTimeCandidates(string?[]? formats, IFormatProvider? provider)
    {
        if (formats is { Length: > 0 })
            return [Format(SampleDate1, formats[0], provider), Format(SampleDate2, formats[0], provider), formats.Length > 1 ? Format(SampleDate1, formats[1], provider) : null];

        return [SampleDate1.ToString(provider), "2024-01-02", "2024-01-02T03:04:05", SampleDate1.ToString("o", CultureInfo.InvariantCulture)];

        static string? Format(DateTime value, string? format, IFormatProvider? provider) => format is null ? null : value.ToString(format, provider);
    }

    private static string?[] DateTimeOffsetCandidates(string?[]? formats, IFormatProvider? provider)
    {
        var sample1 = new DateTimeOffset(SampleDate1, TimeSpan.FromHours(2));
        var sample2 = new DateTimeOffset(SampleDate2);
        if (formats is { Length: > 0 })
            return [Format(sample1, formats[0], provider), Format(sample2, formats[0], provider), formats.Length > 1 ? Format(sample1, formats[1], provider) : null];

        return [sample1.ToString(provider), "2024-01-02T03:04:05+02:00", "2024-01-02", sample1.ToString("o", CultureInfo.InvariantCulture)];

        static string? Format(DateTimeOffset value, string? format, IFormatProvider? provider) => format is null ? null : value.ToString(format, provider);
    }

    private static string?[] DateOnlyCandidates(string? format, IFormatProvider? provider)
    {
        var sample = DateOnly.FromDateTime(SampleDate1);
        return format is null ? [sample.ToString(provider), "2024-01-02"] : [sample.ToString(format, provider), DateOnly.FromDateTime(SampleDate2).ToString(format, provider)];
    }

    private static string?[] TimeOnlyCandidates(string? format, IFormatProvider? provider)
    {
        var sample = TimeOnly.FromDateTime(SampleDate1);
        return format is null ? [sample.ToString(provider), "03:04:05"] : [sample.ToString(format, provider), TimeOnly.FromDateTime(SampleDate2).ToString(format, provider)];
    }

    private static string?[] TimeSpanCandidates(string? format, IFormatProvider? provider)
    {
        var sample = new TimeSpan(1, 2, 3, 4, 5);
        return format is null ? ["01:02:03", "1.02:03:04", sample.ToString()] : [sample.ToString(format, provider), new TimeSpan(0, 2, 3, 4).ToString(format, provider)];
    }

    private static string?[] GuidCandidates(string? format)
        => format is null ? [SampleGuid.ToString("D"), SampleGuid.ToString("N")] : [SampleGuid.ToString(format)];

    private static string?[] DoubleCandidates(IFormatProvider? provider)
        => ["1", 1.5.ToString(provider), "-1", "0"];
}
