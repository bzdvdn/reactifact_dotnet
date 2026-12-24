namespace Reactifact.A2A;
/// <summary>JSON-RPC error object.</summary>
public sealed record JSONRPCError
{
    /// <summary>Error code.</summary>
    public int Code { get; init; }
    /// <summary>Error message.</summary>
    public string Message { get; init; } = "";
    /// <summary>Optional data.</summary>
    public object? Data { get; init; }
}
