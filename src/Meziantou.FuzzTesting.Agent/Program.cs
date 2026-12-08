using Meziantou.FuzzTesting.Core;

namespace Meziantou.FuzzTesting.Agent;

internal static class Program
{
    public static int Main(string[] args)
    {
        NativeMethods.DisableCrashDialogs();
        if (args.Length == 3 && args[0] == "--list" && args[1] == "--assembly")
            return ListTargets(args[2]);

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

    /// <summary>Writes the fuzz targets of the assembly as JSON on the standard output.</summary>
    private static int ListTargets(string assemblyPath)
    {
        // The code of the target runs during the discovery (e.g. the constructors of the value providers): what it
        // writes to the standard output goes to the standard error, so the output is only the list
        var output = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            var loadContext = new TargetLoadContext(assemblyPath);
            var assembly = loadContext.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
            var targets = new List<FuzzTargetInfo>();
            foreach (var target in FuzzTargetDiscovery.Discover(assembly))
            {
                var info = FuzzTargetInfo.Create(target);
                info.ProcessId = 0;
                try
                {
                    _ = FuzzTargetInvoker.Create(target);
                    _ = CustomMutator.Create(target);
                }
                catch (FuzzTargetException ex)
                {
                    info.Error = ex.Message;
                }

                targets.Add(info);
            }

            output.Write(FuzzTargetInfo.SerializeList(targets));
            output.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 2;
        }
    }
}
