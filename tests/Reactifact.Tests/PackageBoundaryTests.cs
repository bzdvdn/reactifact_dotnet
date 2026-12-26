using System.Reflection;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class PackageBoundaryTests
{
    private static string[] ReferencedAssemblies(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(name => name.Name ?? "")
            .Where(name => name.StartsWith("Reactifact", StringComparison.Ordinal))
            .ToArray();

    [Fact]
    public void AspNetCore_Does_Not_Reference_Or_Embed_The_Dashboard()
    {
        var assembly = typeof(ReactifactApiOptions).Assembly;
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();

        Assert.DoesNotContain("Reactifact.AspNetCore.Dashboard", references);
        Assert.DoesNotContain("Reactifact.AI", references);
        Assert.DoesNotContain("Reactifact.Knowledge", references);
        Assert.DoesNotContain("Reactifact.Postgres", references);
        Assert.DoesNotContain(assembly.GetManifestResourceNames(),
            name => name.StartsWith("Reactifact.AspNetCore.templates.", StringComparison.Ordinal));
        Assert.Null(assembly.GetType("Reactifact.AspNetCore.ReactifactPagesEndpointExtensions", throwOnError: false));
        Assert.Null(assembly.GetType("Reactifact.AspNetCore.UiTraceService", throwOnError: false));
    }

    [Fact]
    public void Dashboard_References_AspNetCore_And_Embeds_Templates()
    {
        var assembly = typeof(ReactifactPagesEndpointExtensions).Assembly;
        var references = assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();

        Assert.Contains("Reactifact.AspNetCore", references);
        Assert.Contains(assembly.GetManifestResourceNames(),
            name => name == "Reactifact.AspNetCore.Dashboard.templates.traces.html");
    }

    [Fact]
    public void Core_Runtime_Has_No_Hidden_AI_Knowledge_Web_Or_Store_Dependency()
    {
        var references = ReferencedAssemblies(typeof(Flow).Assembly);
        var forbidden = new[]
        {
            "Reactifact.AI", "Reactifact.Knowledge", "Reactifact.AspNetCore",
            "Reactifact.AspNetCore.Dashboard", "Reactifact.Hosting",
            "Reactifact.Sqlite", "Reactifact.Postgres", "Reactifact.Knowledge.Postgres",
        };
        Assert.All(forbidden, name => Assert.DoesNotContain(name, references));
    }

    [Fact]
    public void Postgres_Persistence_Does_Not_Depend_On_Knowledge_Or_AI()
    {
        var references = ReferencedAssemblies(typeof(Reactifact.Postgres.PostgresSessionStore).Assembly);
        Assert.DoesNotContain("Reactifact.Knowledge", references);
        Assert.DoesNotContain("Reactifact.AI", references);
        Assert.DoesNotContain("Reactifact.Knowledge.Postgres", references);
        Assert.Null(typeof(Reactifact.Postgres.PostgresSessionStore).Assembly.GetType(
            "Reactifact.Postgres.PgVectorIndex", throwOnError: false));
        Assert.Null(typeof(Reactifact.Postgres.PostgresSessionStore).Assembly.GetType(
            "Reactifact.Postgres.PostgresDocumentArchive", throwOnError: false));
        Assert.Null(typeof(Reactifact.Postgres.PostgresSessionStore).Assembly.GetType(
            "Reactifact.Postgres.PostgresJobLedger", throwOnError: false));
    }

    [Fact]
    public void Knowledge_Postgres_References_Postgres_And_Knowledge()
    {
        var references = ReferencedAssemblies(typeof(Reactifact.Knowledge.Postgres.PgVectorIndex).Assembly);
        Assert.Contains("Reactifact.Postgres", references);
        Assert.Contains("Reactifact.Knowledge", references);
    }

    [Fact]
    public void Sqlite_Persistence_Does_Not_Depend_On_Knowledge_Or_AI()
    {
        var references = ReferencedAssemblies(typeof(Reactifact.Sqlite.SqliteSessionStore).Assembly);
        Assert.DoesNotContain("Reactifact.Knowledge", references);
        Assert.DoesNotContain("Reactifact.AI", references);
        Assert.DoesNotContain("Reactifact.Postgres", references);
    }
}
