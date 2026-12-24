namespace Reactifact.A2A;
/// <summary>JSON-RPC 2.0 response envelope.</summary>
public sealed record JSONRPCResponse
{
    /// <summary>Protocol version (2.0).</summary>
    public string JsonRpc { get; init; } = "2.0";
    /// <summary>Request id echoed back.</summary>
    public object? Id { get; init; }
    /// <summary>Successful result.</summary>
    public object? Result { get; init; }
    /// <summary>Error, when failed.</summary>
    public JSONRPCError? Error { get; init; }
    /// <summary>Creates an ok response.</summary>
    public static JSONRPCResponse Ok(object? id, object? result) => new() { Id = id, Result = result };
    /// <summary>Creates an error response.</summary>
    public static JSONRPCResponse Fail(object? id, int code, string message, object? data = null) =>
        new() { Id = id, Error = new JSONRPCError { Code = code, Message = message, Data = data } };
}
