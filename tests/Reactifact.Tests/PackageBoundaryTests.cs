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

    [Fact]
    public void Mcp_AspNetCore_Maps_Mcp_Without_Web_AI_Or_Persistence_Dependencies()
    {
        var references = ReferencedAssemblies(typeof(Reactifact.Mcp.AspNetCore.McpHttpEndpointOptions).Assembly);
        Assert.Contains("Reactifact.Mcp", references);
        Assert.DoesNotContain("Reactifact.AspNetCore", references);
        Assert.DoesNotContain("Reactifact.AspNetCore.Dashboard", references);
        Assert.DoesNotContain("Reactifact.AI", references);
        Assert.DoesNotContain("Reactifact.Knowledge", references);
        Assert.DoesNotContain("Reactifact.Sqlite", references);
        Assert.DoesNotContain("Reactifact.Postgres", references);
    }

    [Fact]
    public void Mcp_References_Core_And_AI_But_Not_Web_Or_Knowledge()
    {
        var references = ReferencedAssemblies(typeof(Reactifact.Mcp.McpToolResult).Assembly);
        Assert.Contains("Reactifact", references);
        Assert.Contains("Reactifact.AI", references);
        Assert.DoesNotContain("Reactifact.AspNetCore", references);
        Assert.DoesNotContain("Reactifact.Knowledge", references);
        Assert.DoesNotContain("Reactifact.Sqlite", references);
        Assert.DoesNotContain("Reactifact.Postgres", references);
    }

    [Fact]
    public void Core_Adjacent_Packages_Keep_Their_Dependency_Edges()
    {
        Assert.Empty(ReferencedAssemblies(typeof(Flow).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.Logging.LoggingHandle).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.Hosting.ReactifactOptions).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.AI.LLMToolCall).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.Sqlite.SqliteSessionStore).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.Postgres.PostgresSessionStore).Assembly));
        Assert.Equal(["Reactifact"], ReferencedAssemblies(typeof(Reactifact.AspNetCore.ReactifactApiOptions).Assembly));
    }

    [Fact]
    public void Integrations_Keep_Ai_Web_And_Knowledge_Edges_Separated()
    {
        var aiMicrosoft = ReferencedAssemblies(typeof(Reactifact.AI.FakeChatClient).Assembly);
        Assert.Contains("Reactifact.AI", aiMicrosoft);
        Assert.DoesNotContain("Reactifact.AspNetCore", aiMicrosoft);
        Assert.DoesNotContain("Reactifact.Knowledge", aiMicrosoft);

        var sandbox = ReferencedAssemblies(typeof(Reactifact.Sandbox.SandboxResult).Assembly);
        Assert.Contains("Reactifact.AI", sandbox);
        Assert.DoesNotContain("Reactifact.AspNetCore", sandbox);
        Assert.DoesNotContain("Reactifact.Knowledge", sandbox);

        var masking = ReferencedAssemblies(typeof(Reactifact.Masking.DictionaryDetector).Assembly);
        Assert.Contains("Reactifact.AI", masking);
        Assert.DoesNotContain("Reactifact.AspNetCore", masking);
        Assert.DoesNotContain("Reactifact.Knowledge", masking);

        var maskingSqlite = ReferencedAssemblies(typeof(Reactifact.Masking.Sqlite.SqliteDictionaryDetector).Assembly);
        Assert.Contains("Reactifact.Masking", maskingSqlite);
        Assert.DoesNotContain("Reactifact.AspNetCore", maskingSqlite);

        var a2a = ReferencedAssemblies(typeof(Reactifact.A2A.A2AClient).Assembly);
        Assert.Contains("Reactifact.AI", a2a);
        Assert.DoesNotContain("Reactifact.AspNetCore", a2a);
        Assert.DoesNotContain("Reactifact.Knowledge", a2a);

        var a2aAspNetCore = ReferencedAssemblies(typeof(Reactifact.A2A.A2AEndpointExtensions).Assembly);
        Assert.Contains("Reactifact.A2A", a2aAspNetCore);
        Assert.DoesNotContain("Reactifact.AspNetCore", a2aAspNetCore);
        Assert.DoesNotContain("Reactifact.Knowledge", a2aAspNetCore);
    }

    [Fact]
    public void Knowledge_Packages_Do_Not_Leak_Web_Or_Persistence_Dependencies()
    {
        var knowledge = ReferencedAssemblies(typeof(Reactifact.Knowledge.KnowledgePipeline).Assembly);
        Assert.Contains("Reactifact.AI", knowledge);
        Assert.DoesNotContain("Reactifact.AspNetCore", knowledge);
        Assert.DoesNotContain("Reactifact.Sqlite", knowledge);
        Assert.DoesNotContain("Reactifact.Postgres", knowledge);

        var knowledgeSqlite = ReferencedAssemblies(typeof(Reactifact.Knowledge.SqliteIndex).Assembly);
        Assert.Contains("Reactifact.Knowledge", knowledgeSqlite);
        Assert.DoesNotContain("Reactifact.AspNetCore", knowledgeSqlite);
        Assert.DoesNotContain("Reactifact.Postgres", knowledgeSqlite);

        var knowledgePostgres = ReferencedAssemblies(typeof(Reactifact.Knowledge.Postgres.PgVectorIndex).Assembly);
        Assert.Contains("Reactifact.Postgres", knowledgePostgres);
        Assert.Contains("Reactifact.Knowledge", knowledgePostgres);
        Assert.DoesNotContain("Reactifact.AspNetCore", knowledgePostgres);

        var knowledgeAspNetCore = ReferencedAssemblies(typeof(Reactifact.Knowledge.AspNetCore.KnowledgeEndpointExtensions).Assembly);
        Assert.Contains("Reactifact.Knowledge", knowledgeAspNetCore);
        Assert.DoesNotContain("Reactifact.Postgres", knowledgeAspNetCore);

        var knowledgeCloud = ReferencedAssemblies(typeof(Reactifact.Knowledge.Cloud.S3Connector).Assembly);
        Assert.Contains("Reactifact.Knowledge", knowledgeCloud);
        Assert.DoesNotContain("Reactifact.AspNetCore", knowledgeCloud);
        Assert.DoesNotContain("Reactifact.Postgres", knowledgeCloud);
    }

    [Fact]
    public void Cli_Tools_Keep_Core_And_Knowledge_Dependency_Boundaries()
    {
        var cli = ReferencedAssemblies(Assembly.Load("Reactifact.Cli"));
        Assert.Contains("Reactifact", cli);
        Assert.Contains("Reactifact.Sqlite", cli);
        Assert.Contains("Reactifact.Logging", cli);
        Assert.DoesNotContain("Reactifact.AI", cli);
        Assert.DoesNotContain("Reactifact.Knowledge", cli);
        Assert.DoesNotContain("Reactifact.AspNetCore", cli);
        Assert.DoesNotContain("Reactifact.Postgres", cli);

        var knowledgeCli = ReferencedAssemblies(typeof(Reactifact.Knowledge.Cli.KnowledgeCliApp).Assembly);
        Assert.Contains("Reactifact.Knowledge", knowledgeCli);
        Assert.Contains("Reactifact.Knowledge.Sqlite", knowledgeCli);
        Assert.Contains("Reactifact.Knowledge.Postgres", knowledgeCli);
        Assert.DoesNotContain("Reactifact.AspNetCore", knowledgeCli);
    }
}
