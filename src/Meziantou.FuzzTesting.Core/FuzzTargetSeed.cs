using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Meziantou.FuzzTesting.Core;

/// <summary>
/// An input the code of a fuzz target defines: a <see cref="FuzzSeedAttribute"/>, an item of a
/// <see cref="FuzzSeedSourceAttribute"/>, or of <see cref="FuzzTargetDefinition.Seeds"/>.
/// </summary>
public sealed class FuzzTargetSeed
{
    private const int MaxTextLength = 32;

    internal FuzzTargetSeed(FuzzSeedAttribute attribute)
    {
        Data = attribute.Data;
        DisplayName = "[FuzzSeed] " + (attribute.Name ?? GetText(attribute.Text) ?? GetHexadecimal(attribute.Data));
    }

    /// <param name="source">The member that returned the input.</param>
    /// <param name="index">The index of the input in the items of the member.</param>
    /// <param name="name">The name given to the input, if any.</param>
    /// <param name="data">The input.</param>
    internal FuzzTargetSeed(string source, int index, string? name, byte[] data)
    {
        Data = data;

        // Most of the computed inputs are bytes, even when they are text
        var description = name is not null ? Escape(name) : Utf8.IsValid(data) ? GetText(Encoding.UTF8.GetString(data)) : GetHexadecimal(data);
        DisplayName = string.Create(CultureInfo.InvariantCulture, $"{source}[{index}]") + (string.IsNullOrEmpty(description) ? "" : " " + description);
    }

    /// <summary>The input.</summary>
    public byte[] Data { get; }

    /// <summary>
    /// Where the input comes from and its name, or the start of its value: <c>[FuzzSeed] empty object</c>,
    /// <c>GetReaderSeeds[3] quoted</c>, <c>Seeds[0] a,b</c>. A single line.
    /// </summary>
    public string DisplayName { get; }

    public override string ToString() => DisplayName;

    private static string? GetText(string? text)
    {
        if (text is null || text.Length <= MaxTextLength)
            return text is null ? null : Escape(text);

        return Escape(text[..(char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength)]) + "…";
    }

    private static string GetHexadecimal(byte[] data)
    {
        var hex = Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, 16)));
        return data.Length <= 16 ? hex : hex + "…";
    }

    /// <summary>Escapes the control characters and the unpaired surrogates, so the name is a single readable line that can be encoded.</summary>
    private static string Escape(string text)
    {
        var result = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (i + 1 < text.Length && char.IsSurrogatePair(c, text[i + 1]))
            {
                result.Append(c).Append(text[++i]);
                continue;
            }

            var escaped = c switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                '\0' => "\\0",
                _ when char.IsControl(c) || char.IsSurrogate(c) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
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
}
