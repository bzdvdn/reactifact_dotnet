namespace Reactifact.A2A;
/// <summary>A2A JSON-RPC error codes.</summary>
public static class A2AErrorCode
{
    /// <summary>JSON parse error.</summary>
    public const int ParseError = -32700;
    /// <summary>Invalid request.</summary>
    public const int InvalidRequest = -32600;
    /// <summary>Method not found.</summary>
    public const int MethodNotFound = -32601;
    /// <summary>Invalid params.</summary>
    public const int InvalidParams = -32602;
    /// <summary>Internal error.</summary>
    public const int InternalError = -32603;
    /// <summary>Task not found.</summary>
    public const int TaskNotFound = -32001;
    /// <summary>Task not cancelable.</summary>
    public const int TaskNotCancelable = -32002;
    /// <summary>Unsupported operation.</summary>
    public const int UnsupportedOperation = -32004;
}
