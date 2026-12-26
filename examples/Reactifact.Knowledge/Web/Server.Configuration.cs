using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

public static partial class KnowledgeServer
{
    private static void AddLocalAppSettings(WebApplicationBuilder builder)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(start));
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "appsettings.json");
                if (File.Exists(candidate))
                {
                    builder.Configuration.AddJsonFile(
                        new PhysicalFileProvider(directory.FullName),
                        "appsettings.json",
                        optional: true,
                        reloadOnChange: false);
                    return;
                }
                directory = directory.Parent;
            }
        }
    }

    private static LLMSpec? ReadLLMSpec(IConfiguration configuration)
    {
        var section = configuration.GetSection("Reactifact:AI");
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetChildren())
        {
            if (child.Value is not null)
            {
                values[child.Key] = child.Value;
            }
        }
        return values.Count == 0 ? null : LLMSpec.FromMapping(values);
    }
}
