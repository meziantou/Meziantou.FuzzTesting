using System.Diagnostics;

namespace RaceDetector.Targets;

/// <summary>A command that starts other programs, like <c>dotnet test</c>.</summary>
internal static class Children
{
    public static async Task<int> Run()
    {
        var children = Enumerable.Range(0, 2).Select(async _ =>
        {
            using var process = Process.Start(Environment.ProcessPath!, [typeof(Children).Assembly.Location, "LostUpdate"]);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        });
        return (await Task.WhenAll(children).ConfigureAwait(false)).Max();
    }
}
