using Meziantou.FuzzTesting.Bench;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage.Text);
    return 0;
}

try
{
    return args[0] switch
    {
        "run" => await RunCommand.RunAsync(args[1..]),
        "report" => ReportCommand.Run(args[1..]),
        _ => throw new BenchException($"Unknown command '{args[0]}'.\n\n{Usage.Text}"),
    };
}
catch (BenchException ex)
{
    Console.Error.WriteLine("error: " + ex.Message);
    return 2;
}
