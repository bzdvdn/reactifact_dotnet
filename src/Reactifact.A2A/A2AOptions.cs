namespace Reactifact.A2A;
/// <summary>Configuration for <see cref="A2AEndpointExtensions.MapA2A"/>.</summary>
public sealed class A2AOptions
{
    /// <summary>Agent name advertised on the card.</summary>
    public string Name { get; set; } = "reactifact";
    /// <summary>Card description.</summary>
    public string Description { get; set; } = "A reactifact agent, exposed over the Agent2Agent protocol.";
    /// <summary>Explicit endpoint URL; derived from request when null.</summary>
    public string? Url { get; set; }
    /// <summary>Agent version; defaults to package version.</summary>
    public string? Version { get; set; }
    /// <summary>Route prefix.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>Creates the seed artifact for a new task; defaults to <see cref="A2AUserMessage"/>.</summary>
    public Func<Context, string, string>? CreateMessage { get; set; }
    /// <summary>Extracts the reply from the finished context.</summary>
    public Func<Context, string, string>? Reply { get; set; }
    /// <summary>Optional task context factory.</summary>
    public Func<Context>? ContextFactory { get; set; }
    /// <summary>Run budget for task execution.</summary>
    public Budget? Budget { get; set; }
    /// <summary>Maximum generations per task run.</summary>
    public int MaxIterations { get; set; } = 100;
    /// <summary>
    /// Maximum number of retained in-process A2A tasks before the oldest
    /// completed task is evicted (default 512).
    /// </summary>
    public int MaxTasks { get; set; } = 512;
    /// <summary>
    /// Maximum accepted JSON-RPC request body size in bytes; 0 disables the
    /// check (default 1 MiB).
    /// </summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;
    /// <summary>
    /// Require an authorized user on all mapped A2A endpoints. When null
    /// (default), authorization is required automatically if the host
    /// registered ASP.NET Core authorization services; set false to explicitly
    /// allow anonymous access.
    /// </summary>
    public bool? RequireAuthorization { get; set; }
}
