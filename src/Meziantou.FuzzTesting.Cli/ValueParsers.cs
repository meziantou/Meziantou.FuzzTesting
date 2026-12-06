using System.CommandLine.Parsing;
using System.Globalization;

namespace Meziantou.FuzzTesting.Cli;

internal static class ValueParsers
{
    /// <summary>Parses a duration: <c>500ms</c>, <c>10s</c>, <c>5m</c>, <c>2h</c>, <c>1d</c>. A number without unit is in seconds.</summary>
    public static bool TryParseDuration(string value, out TimeSpan result)
    {
        result = default;
        value = value.Trim();
        var (number, unit) = Split(value);
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            return false;

        TimeSpan? parsed = unit.ToLowerInvariant() switch
        {
            "ms" => TimeSpan.FromMilliseconds(amount),
            "" or "s" or "sec" => TimeSpan.FromSeconds(amount),
            "m" or "min" => TimeSpan.FromMinutes(amount),
            "h" => TimeSpan.FromHours(amount),
            "d" => TimeSpan.FromDays(amount),
            _ => null,
        };

        if (parsed is null)
            return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out result);

        result = parsed.Value;
        return true;
    }

    /// <summary>Parses a size in MB: <c>512</c>, <c>512MB</c>, <c>2GB</c>, <c>4096KB</c>.</summary>
    public static bool TryParseSizeMB(string value, out int result)
    {
        result = 0;
        var (number, unit) = Split(value.Trim());
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            return false;

        double? megabytes = unit.ToUpperInvariant() switch
        {
            "" or "M" or "MB" => amount,
            "K" or "KB" => amount / 1024,
            "G" or "GB" => amount * 1024,
            _ => null,
        };

        if (megabytes is null || megabytes > int.MaxValue)
            return false;

        result = (int)Math.Ceiling(megabytes.Value);
        return true;
    }

    /// <summary>Parses a size in KB: <c>256</c>, <c>256KB</c>, <c>1MB</c>.</summary>
    public static bool TryParseSizeKB(string value, out int result)
    {
        result = 0;
        var (number, unit) = Split(value.Trim());
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            return false;

        double? kilobytes = unit.ToUpperInvariant() switch
        {
            "" or "K" or "KB" => amount,
            "M" or "MB" => amount * 1024,
            _ => null,
        };

        if (kilobytes is null || kilobytes > int.MaxValue)
            return false;

        result = (int)Math.Ceiling(kilobytes.Value);
        return true;
    }

    public static TimeSpan? ParseDuration(ArgumentResult result)
    {
        var token = result.Tokens.Single().Value;
        if (TryParseDuration(token, out var value))
            return value;

        result.AddError($"Invalid duration '{token}'. Examples: 500ms, 10s, 5m, 2h.");
        return null;
    }

    public static int? ParseSizeMB(ArgumentResult result)
    {
        var token = result.Tokens.Single().Value;
        if (TryParseSizeMB(token, out var value))
            return value;

        result.AddError($"Invalid size '{token}'. Examples: 512, 512MB, 2GB.");
        return null;
    }

    public static int? ParseSizeKB(ArgumentResult result)
    {
        var token = result.Tokens.Single().Value;
        if (TryParseSizeKB(token, out var value))
            return value;

        result.AddError($"Invalid size '{token}'. Examples: 256, 256KB, 1MB.");
        return null;
    }

    private static (string Number, string Unit) Split(string value)
    {
        var index = 0;
        while (index < value.Length && (char.IsAsciiDigit(value[index]) || value[index] == '.'))
        {
            index++;
        }

        return (value[..index], value[index..].Trim());
    }
}
