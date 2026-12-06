namespace Meziantou.FuzzTesting.Agent;

internal static class Program
{
    public static int Main(string[] args)
    {
        NativeMethods.DisableCrashDialogs();
        AgentArguments arguments;
        try
        {
            arguments = AgentArguments.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        return new AgentHost(arguments).Run();
    }
}
