namespace Reactifact.KnowledgeExample;

public static partial class KnowledgeServer
{
    private static string ReadWebAsset(string name)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "knowledge-web", name);
        if (File.Exists(local))
        {
            return File.ReadAllText(local);
        }
        var source = Path.Combine(Directory.GetCurrentDirectory(),
            "examples", "Reactifact.Knowledge", "Web", "templates", name);
        return File.Exists(source) ? File.ReadAllText(source) : $"missing asset: {name}";
    }
}
