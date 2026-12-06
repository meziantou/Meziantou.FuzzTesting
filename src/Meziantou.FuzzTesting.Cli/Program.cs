namespace Meziantou.FuzzTesting.Cli;

internal static class Program
{
    public static Task<int> Main(string[] args) => CliApplication.RunConsoleAsync(args);
}
