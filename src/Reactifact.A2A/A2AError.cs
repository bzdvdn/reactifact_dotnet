namespace Reactifact.A2A;
/// <summary>Error raised when a remote A2A server returns a JSON-RPC error.</summary>
public sealed class A2AError : Exception
{
    /// <summary>Creates an A2A error.</summary>
    public A2AError(int code, string message, object? data = null) : base($"A2A error {code}: {message}")
    {
        Code = code;
        Data = data;
    }
    /// <summary>JSON-RPC error code.</summary>
    public int Code { get; }
    /// <summary>Optional error data.</summary>
    public new object? Data { get; }
}
