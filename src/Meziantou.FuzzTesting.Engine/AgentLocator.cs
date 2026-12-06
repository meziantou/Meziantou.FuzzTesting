namespace Meziantou.FuzzTesting.Engine;

internal static class AgentLocator
{
    public const string AgentFileName = "Meziantou.FuzzTesting.Agent.dll";

    public static string GetDefaultAgentPath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "agent", AgentFileName);
        if (File.Exists(path))
            return path;

        path = Path.Combine(Path.GetDirectoryName(typeof(AgentLocator).Assembly.Location)!, "agent", AgentFileName);
        if (File.Exists(path))
            return path;

        throw new FileNotFoundException($"The fuzzing agent '{AgentFileName}' was not found in the 'agent' folder", path);
    }
}
