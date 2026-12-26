using System.Globalization;
using System.Net;
using System.Numerics;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Runtime;

namespace SelfFuzz;

#pragma warning disable MA0011 // The methods without a format provider are hooked too

public static class ParseHookTargets
{
    private static readonly CultureInfo?[] Cultures = [null, CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("fr-FR"), CultureInfo.GetCultureInfo("ar-SA"), CultureInfo.GetCultureInfo("th-TH")];

    /// <summary>The hooks that parse dates and times do what the methods do, with invalid formats and styles too.</summary>
    [FuzzTarget(MaxLength = 128)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\0\u0001\0yyyy-MM-dd\\ 2024-01-02")]
    [FuzzSeed("\0\u0001\0HH:mm\\ 10:20")]
    [FuzzSeed("\0\u0001\0hh\\\\:mm\\ 10:20")]
    [FuzzSeed("\0\u0001\0o\\ 2024-01-02T03:04:05.0000000Z")]
    public static void Dates(FuzzInput input)
    {
        var flags = input.ReadByte();
        var provider = Cultures[input.ReadByte() % Cultures.Length];
        var styles = (DateTimeStyles)input.ReadByte();
        var format = ReadString(input, isNull: (flags & 7) == 7);
        var s = ReadString(input, isNull: (flags & 0x38) == 0x38);
        string?[]? formats = (flags & 0x40) != 0 ? [format, "yyyy"] : ["d", format];

        HookAssert.Same("DateTime.Parse", () => DateTime.Parse(s!), site => CmpLog.DateTimeParse(s!, site));
        HookAssert.Same("DateTime.Parse", () => DateTime.Parse(s!, provider), site => CmpLog.DateTimeParseProvider(s!, provider, site));
        HookAssert.Same("DateTime.Parse", () => DateTime.Parse(s!, provider, styles), site => CmpLog.DateTimeParseStyles(s!, provider, styles, site));
        HookAssert.Same("DateTime.Parse", () => DateTime.Parse(s.AsSpan(), provider, styles), site => CmpLog.DateTimeParseChars(s, provider, styles, site));
        HookAssert.Same("DateTime.TryParse", () => (DateTime.TryParse(s, out var r), r), site => (CmpLog.DateTimeTryParse(s, out var r, site), r));
        HookAssert.Same("DateTime.TryParse", () => (DateTime.TryParse(s, provider, styles, out var r), r), site => (CmpLog.DateTimeTryParseStyles(s, provider, styles, out var r, site), r));
        HookAssert.Same("DateTime.TryParse", () => (DateTime.TryParse(s.AsSpan(), provider, styles, out var r), r), site => (CmpLog.DateTimeTryParseChars(s, provider, styles, out var r, site), r));
        HookAssert.Same("DateTime.ParseExact", () => DateTime.ParseExact(s!, format!, provider), site => CmpLog.DateTimeParseExact(s!, format!, provider, site));
        HookAssert.Same("DateTime.ParseExact", () => DateTime.ParseExact(s!, format!, provider, styles), site => CmpLog.DateTimeParseExactStyles(s!, format!, provider, styles, site));
        HookAssert.Same("DateTime.ParseExact", () => DateTime.ParseExact(s.AsSpan(), format, provider, styles), site => CmpLog.DateTimeParseExactChars(s, format, provider, styles, site));
        HookAssert.Same("DateTime.TryParseExact", () => (DateTime.TryParseExact(s, format, provider, styles, out var r), r), site => (CmpLog.DateTimeTryParseExact(s, format, provider, styles, out var r, site), r));
        HookAssert.Same("DateTime.TryParseExact", () => (DateTime.TryParseExact(s, formats, provider, styles, out var r), r), site => (CmpLog.DateTimeTryParseExactFormats(s, formats, provider, styles, out var r, site), r));
        HookAssert.Same("DateTime.TryParseExact", () => (DateTime.TryParseExact(s.AsSpan(), format, provider, styles, out var r), r), site => (CmpLog.DateTimeTryParseExactChars(s, format, provider, styles, out var r, site), r));

        HookAssert.Same("DateTimeOffset.Parse", () => DateTimeOffset.Parse(s!), site => CmpLog.DateTimeOffsetParse(s!, site));
        HookAssert.Same("DateTimeOffset.Parse", () => DateTimeOffset.Parse(s!, provider), site => CmpLog.DateTimeOffsetParseProvider(s!, provider, site));
        HookAssert.Same("DateTimeOffset.Parse", () => DateTimeOffset.Parse(s!, provider, styles), site => CmpLog.DateTimeOffsetParseStyles(s!, provider, styles, site));
        HookAssert.Same("DateTimeOffset.Parse", () => DateTimeOffset.Parse(s.AsSpan(), provider, styles), site => CmpLog.DateTimeOffsetParseChars(s, provider, styles, site));
        HookAssert.Same("DateTimeOffset.TryParse", () => (DateTimeOffset.TryParse(s, out var r), r), site => (CmpLog.DateTimeOffsetTryParse(s, out var r, site), r));
        HookAssert.Same("DateTimeOffset.TryParse", () => (DateTimeOffset.TryParse(s, provider, styles, out var r), r), site => (CmpLog.DateTimeOffsetTryParseStyles(s, provider, styles, out var r, site), r));
        HookAssert.Same("DateTimeOffset.TryParse", () => (DateTimeOffset.TryParse(s.AsSpan(), provider, styles, out var r), r), site => (CmpLog.DateTimeOffsetTryParseChars(s, provider, styles, out var r, site), r));
        HookAssert.Same("DateTimeOffset.ParseExact", () => DateTimeOffset.ParseExact(s!, format!, provider), site => CmpLog.DateTimeOffsetParseExact(s!, format!, provider, site));
        HookAssert.Same("DateTimeOffset.ParseExact", () => DateTimeOffset.ParseExact(s!, format!, provider, styles), site => CmpLog.DateTimeOffsetParseExactStyles(s!, format!, provider, styles, site));
        HookAssert.Same("DateTimeOffset.ParseExact", () => DateTimeOffset.ParseExact(s.AsSpan(), format, provider, styles), site => CmpLog.DateTimeOffsetParseExactChars(s, format, provider, styles, site));
        HookAssert.Same("DateTimeOffset.TryParseExact", () => (DateTimeOffset.TryParseExact(s, format, provider, styles, out var r), r), site => (CmpLog.DateTimeOffsetTryParseExact(s, format, provider, styles, out var r, site), r));
        HookAssert.Same("DateTimeOffset.TryParseExact", () => (DateTimeOffset.TryParseExact(s, formats, provider, styles, out var r), r), site => (CmpLog.DateTimeOffsetTryParseExactFormats(s, formats, provider, styles, out var r, site), r));
        HookAssert.Same("DateTimeOffset.TryParseExact", () => (DateTimeOffset.TryParseExact(s.AsSpan(), format, provider, styles, out var r), r), site => (CmpLog.DateTimeOffsetTryParseExactChars(s, format, provider, styles, out var r, site), r));

        HookAssert.Same("DateOnly.Parse", () => DateOnly.Parse(s!), site => CmpLog.DateOnlyParse(s!, site));
        HookAssert.Same("DateOnly.TryParse", () => (DateOnly.TryParse(s, out var r), r), site => (CmpLog.DateOnlyTryParse(s, out var r, site), r));
        HookAssert.Same("DateOnly.ParseExact", () => DateOnly.ParseExact(s!, format!), site => CmpLog.DateOnlyParseExact(s!, format!, site));
        HookAssert.Same("DateOnly.TryParseExact", () => (DateOnly.TryParseExact(s, format, out var r), r), site => (CmpLog.DateOnlyTryParseExact(s, format, out var r, site), r));
        HookAssert.Same("DateOnly.TryParseExact", () => (DateOnly.TryParseExact(s, format, provider, styles, out var r), r), site => (CmpLog.DateOnlyTryParseExactStyles(s, format, provider, styles, out var r, site), r));

        HookAssert.Same("TimeOnly.Parse", () => TimeOnly.Parse(s!), site => CmpLog.TimeOnlyParse(s!, site));
        HookAssert.Same("TimeOnly.TryParse", () => (TimeOnly.TryParse(s, out var r), r), site => (CmpLog.TimeOnlyTryParse(s, out var r, site), r));
        HookAssert.Same("TimeOnly.ParseExact", () => TimeOnly.ParseExact(s!, format!), site => CmpLog.TimeOnlyParseExact(s!, format!, site));
        HookAssert.Same("TimeOnly.TryParseExact", () => (TimeOnly.TryParseExact(s, format, out var r), r), site => (CmpLog.TimeOnlyTryParseExact(s, format, out var r, site), r));

        HookAssert.Same("TimeSpan.Parse", () => TimeSpan.Parse(s!), site => CmpLog.TimeSpanParse(s!, site));
        HookAssert.Same("TimeSpan.TryParse", () => (TimeSpan.TryParse(s, out var r), r), site => (CmpLog.TimeSpanTryParse(s, out var r, site), r));
        HookAssert.Same("TimeSpan.ParseExact", () => TimeSpan.ParseExact(s!, format!, provider), site => CmpLog.TimeSpanParseExact(s!, format!, provider, site));
        HookAssert.Same("TimeSpan.TryParseExact", () => (TimeSpan.TryParseExact(s, format, provider, out var r), r), site => (CmpLog.TimeSpanTryParseExact(s, format, provider, out var r, site), r));
    }

    /// <summary>The hooks that parse numbers do what the methods do, with invalid styles and bases too.</summary>
    [FuzzTarget(MaxLength = 64)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\0\u0001\u0007\0-123")]
    [FuzzSeed("\0\u0001\u007F\u0001(1,234.5e3)")]
    public static void Numbers(FuzzInput input)
    {
        var flags = input.ReadByte();
        var provider = Cultures[input.ReadByte() % Cultures.Length];
        var style = (NumberStyles)(input.ReadUInt16() & 0xFFF);
        var fromBase = (flags & 3) switch { 0 => 2, 1 => 8, 2 => 10, _ => 16 };
        if ((flags & 0x80) != 0)
        {
            fromBase++;
        }

        var s = ReadString(input, isNull: (flags & 0x38) == 0x38);
        Number<byte>(s, style, provider);
        Number<int>(s, style, provider);
        Number<ulong>(s, style, provider);
        Number<Int128>(s, style, provider);
        Number<Half>(s, style, provider);
        Number<double>(s, style, provider);
        Number<decimal>(s, style, provider);

        // .NET takes seconds to parse a number of millions of digits, such as 1E40000000
        Number<BigInteger>(s, s?.Length > 6 ? style & ~NumberStyles.AllowExponent : style, provider);

        HookAssert.Same("Convert.ToByte", () => Convert.ToByte(s), site => CmpLog.ConvertToByte(s, site));
        HookAssert.Same("Convert.ToByte", () => Convert.ToByte(s, fromBase), site => CmpLog.ConvertToByteBase(s, fromBase, site));
        HookAssert.Same("Convert.ToSByte", () => Convert.ToSByte(s!, provider), site => CmpLog.ConvertToSByteProvider(s, provider, site));
        HookAssert.Same("Convert.ToSByte", () => Convert.ToSByte(s, fromBase), site => CmpLog.ConvertToSByteBase(s, fromBase, site));
        HookAssert.Same("Convert.ToInt16", () => Convert.ToInt16(s, fromBase), site => CmpLog.ConvertToInt16Base(s, fromBase, site));
        HookAssert.Same("Convert.ToUInt16", () => Convert.ToUInt16(s, fromBase), site => CmpLog.ConvertToUInt16Base(s, fromBase, site));
        HookAssert.Same("Convert.ToInt32", () => Convert.ToInt32(s, provider), site => CmpLog.ConvertToInt32Provider(s, provider, site));
        HookAssert.Same("Convert.ToInt32", () => Convert.ToInt32(s, fromBase), site => CmpLog.ConvertToInt32Base(s, fromBase, site));
        HookAssert.Same("Convert.ToUInt32", () => Convert.ToUInt32(s, fromBase), site => CmpLog.ConvertToUInt32Base(s, fromBase, site));
        HookAssert.Same("Convert.ToInt64", () => Convert.ToInt64(s, fromBase), site => CmpLog.ConvertToInt64Base(s, fromBase, site));
        HookAssert.Same("Convert.ToUInt64", () => Convert.ToUInt64(s, fromBase), site => CmpLog.ConvertToUInt64Base(s, fromBase, site));
        HookAssert.Same("Convert.ToDouble", () => Convert.ToDouble(s, provider), site => CmpLog.ConvertToDoubleProvider(s, provider, site));
        HookAssert.Same("Convert.ToDecimal", () => Convert.ToDecimal(s, provider), site => CmpLog.ConvertToDecimalProvider(s, provider, site));
    }

    /// <summary>The hooks that parse the other values do what the methods do.</summary>
    [FuzzTarget(MaxLength = 128)]
    [FuzzSeedSource(nameof(RandomInputs.Small), MemberType = typeof(RandomInputs))]
    [FuzzSeed("\0\u0001\0D\\ 00112233-4455-6677-8899-aabbccddeeff")]
    [FuzzSeed("\0\u0001\0N\\ 1.2.3.4")]
    [FuzzSeed("\0\u0001\u0001B\\ http://localhost/a?b#c")]
    [FuzzSeed("\0\u0001\u0008X\\ AQID")]
    public static void Values(FuzzInput input)
    {
        var flags = input.ReadByte();
        var provider = Cultures[input.ReadByte() % Cultures.Length];
        var uriKind = (UriKind)(input.ReadByte() % 4); // 3 is invalid
        var format = ReadString(input, isNull: (flags & 7) == 7);
        var s = ReadString(input, isNull: (flags & 0x38) == 0x38);

        HookAssert.Same("Guid.Parse", () => Guid.Parse(s!), site => CmpLog.GuidParse(s!, site));
        HookAssert.Same("Guid.TryParse", () => (Guid.TryParse(s, out var r), r), site => (CmpLog.GuidTryParse(s, out var r, site), r));
        HookAssert.Same("Guid.ParseExact", () => Guid.ParseExact(s!, format!), site => CmpLog.GuidParseExact(s!, format!, site));
        HookAssert.Same("Guid.TryParseExact", () => (Guid.TryParseExact(s, format, out var r), r), site => (CmpLog.GuidTryParseExact(s, format, out var r, site), r));
        HookAssert.Same("new Guid", () => new Guid(s!), site => CmpLog.NewGuid(s!, site));
        HookAssert.Same("bool.Parse", () => bool.Parse(s!), site => CmpLog.BooleanParse(s!, site));
        HookAssert.Same("bool.TryParse", () => (bool.TryParse(s, out var r), r), site => (CmpLog.BooleanTryParse(s, out var r, site), r));
        HookAssert.Same("Convert.ToBoolean", () => Convert.ToBoolean(s), site => CmpLog.ConvertToBoolean(s, site));
        HookAssert.Same("Convert.ToDateTime", () => Convert.ToDateTime(s, provider), site => CmpLog.ConvertToDateTimeProvider(s, provider, site));
        HookAssert.Same("Version.Parse", () => Version.Parse(s!), site => CmpLog.VersionParse(s!, site));
        HookAssert.Same("Version.TryParse", () => (Version.TryParse(s, out var r), r), site => (CmpLog.VersionTryParse(s, out var r, site), r));
        HookAssert.Same("Version.Parse", () => Version.Parse(s.AsSpan()), site => CmpLog.VersionParseChars(s, site));
        HookAssert.Same("new Version", () => new Version(s!), site => CmpLog.NewVersion(s!, site));
        HookAssert.Same("IPAddress.Parse", () => IPAddress.Parse(s!), site => CmpLog.IPAddressParse(s!, site));
        HookAssert.Same("IPAddress.TryParse", () => (IPAddress.TryParse(s, out var r), r), site => (CmpLog.IPAddressTryParse(s, out var r, site), r));
        HookAssert.Same("Uri.TryCreate", () => (Uri.TryCreate(s, uriKind, out var r), r?.OriginalString), site => (CmpLog.UriTryCreate(s, uriKind, out var r, site), r?.OriginalString));
        HookAssert.Same("new Uri", () => new Uri(s!).OriginalString, site => CmpLog.NewUri(s!, site).OriginalString);
        HookAssert.Same("new Uri", () => new Uri(s!, uriKind).OriginalString, site => CmpLog.NewUriKind(s!, uriKind, site).OriginalString);
        HookAssert.Same("Parse<Guid>", () => Parse<Guid>(s!, provider), site => CmpLog.ParsableParse<Guid>(s!, provider, site));
        HookAssert.Same("Parse<TimeSpan>", () => Parse<TimeSpan>(s!, provider), site => CmpLog.ParsableParse<TimeSpan>(s!, provider, site));

        var buffer1 = new byte[(flags >> 6) * 4];
        var buffer2 = new byte[buffer1.Length];
        HookAssert.Same("Convert.FromBase64String", () => Convert.FromBase64String(s!), site => CmpLog.ConvertFromBase64String(s!, site));
        HookAssert.Same("Convert.TryFromBase64String", () => (Convert.TryFromBase64String(s!, buffer1, out var r), r, Convert.ToHexString(buffer1)), site => (CmpLog.ConvertTryFromBase64String(s!, buffer2, out var r, site), r, Convert.ToHexString(buffer2)));
        HookAssert.Same("Convert.TryFromBase64Chars", () => (Convert.TryFromBase64Chars(s, buffer1, out var r), r, Convert.ToHexString(buffer1)), site => (CmpLog.ConvertTryFromBase64Chars(s, buffer2, out var r, site), r, Convert.ToHexString(buffer2)));
        HookAssert.Same("Convert.FromHexString", () => Convert.FromHexString(s!), site => CmpLog.ConvertFromHexString(s!, site));
    }

    private static void Number<T>(string? s, NumberStyles style, IFormatProvider? provider)
        where T : INumberBase<T>
    {
        var utf8 = LosslessUtf8Encoding.Instance.GetBytes(s ?? "");
        HookAssert.Same("Parse", () => Parse<T>(s!, provider), site => CmpLog.NumberParse<T>(s!, provider, site));
        HookAssert.Same("Parse", () => T.Parse(s!, style, provider), site => CmpLog.NumberParse<T>(s!, style, provider, site));
        HookAssert.Same("Parse", () => T.Parse(s.AsSpan(), style, provider), site => CmpLog.NumberParse<T>(s.AsSpan(), style, provider, site));
        HookAssert.Same("Parse", () => T.Parse(utf8, style, provider), site => CmpLog.NumberParse<T>(utf8, style, provider, site));
        HookAssert.Same("TryParse", () => (TryParse<T>(s, provider, out var r), r), site => (CmpLog.NumberTryParse<T>(s, provider, out var r, site), r));
        HookAssert.Same("TryParse", () => (T.TryParse(s, style, provider, out var r), r), site => (CmpLog.NumberTryParse<T>(s, style, provider, out var r, site), r));
        HookAssert.Same("TryParse", () => (T.TryParse(s.AsSpan(), style, provider, out var r), r), site => (CmpLog.NumberTryParse<T>(s.AsSpan(), style, provider, out var r, site), r));
        HookAssert.Same("TryParse", () => (T.TryParse(utf8, style, provider, out var r), r), site => (CmpLog.NumberTryParse<T>(utf8, style, provider, out var r, site), r));
    }

    // With T : INumberBase<T>, T.Parse(string, provider) is the method for spans: it throws another exception for null
    private static T Parse<T>(string s, IFormatProvider? provider)
        where T : IParsable<T>
        => T.Parse(s, provider);

    private static bool TryParse<T>(string? s, IFormatProvider? provider, out T? result)
        where T : IParsable<T>
        => T.TryParse(s, provider, out result);

    private static string? ReadString(FuzzInput input, bool isNull)
    {
        var value = input.ReadString(encoding: LosslessUtf8Encoding.Instance);
        return isNull ? null : value;
    }
}
