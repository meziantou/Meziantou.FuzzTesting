using Acornima;
using HtmlAgilityPack;
using Markdig;
using Meziantou.FuzzTesting;
using NuGet.Versioning;
using Tomlyn.Parsing;
using YamlDotNet.RepresentationModel;

namespace FuzzBench.Targets;

/// <summary>
/// Coverage targets: parsers of NuGet packages, run with <c>--include</c> so the package is instrumented. The benchmark
/// measures the coverage reached in a fixed number of executions. Every exception is caught: a bug of the library must
/// not stop the measurement.
/// </summary>
public static class LibraryTargets
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    [FuzzTarget(MaxLength = 4096)]
    public static void Yaml(FuzzInput input)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(input.ReadRemainingString()));
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Toml(FuzzInput input)
    {
        try
        {
            _ = SyntaxParser.Parse(input.ReadRemainingString(), "input.toml", validate: true);
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Markdown(FuzzInput input)
    {
        try
        {
            _ = Markdig.Markdown.ToHtml(input.ReadRemainingString(), MarkdownPipeline);
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Html(FuzzInput input)
    {
        try
        {
            var document = new HtmlDocument();
            document.LoadHtml(input.ReadRemainingString());
            _ = document.DocumentNode.OuterHtml;
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void Json(FuzzInput input)
    {
        try
        {
            _ = Newtonsoft.Json.Linq.JToken.Parse(input.ReadRemainingString());
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 4096)]
    public static void JavaScript(FuzzInput input)
    {
        try
        {
            _ = new Parser().ParseScript(input.ReadRemainingString());
        }
        catch (Exception)
        {
        }
    }

    [FuzzTarget(MaxLength = 256)]
    public static void NuGetVersionRange(FuzzInput input)
    {
        try
        {
            var text = input.ReadRemainingString();
            if (VersionRange.TryParse(text, out var range))
            {
                _ = range.ToNormalizedString();
                _ = range.Satisfies(new NuGetVersion(1, 2, 3, "beta.1"));
            }

            if (NuGetVersion.TryParse(text, out var version))
                _ = version.ToFullString();
        }
        catch (Exception)
        {
        }
    }
}
