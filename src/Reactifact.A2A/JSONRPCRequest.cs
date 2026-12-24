using System.Text.Json;
namespace Reactifact.A2A;
/// <summary>JSON-RPC 2.0 request envelope.</summary>
public sealed record JSONRPCRequest
{
    /// <summary>Protocol version (2.0).</summary>
    public string JsonRpc { get; init; } = "2.0";
    /// <summary>Request id.</summary>
    public object? Id { get; init; }
    /// <summary>Method name.</summary>
    public string Method { get; init; } = "";
    /// <summary>Params object.</summary>
    public JsonElement Params { get; init; }
}
