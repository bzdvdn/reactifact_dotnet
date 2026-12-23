using System.Diagnostics;
using System.Text.Json;

namespace Reactifact.Mcp;

internal sealed class McpStdioTransport : IMcpTransport
{
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TextWriter _input;
    private readonly TextReader _output;
    private readonly StreamReader _error;
    private long _nextId;

    private McpStdioTransport(Process process)
    {
        _process = process;
        _input = process.StandardInput;
        _output = process.StandardOutput;
        _error = process.StandardError;
    }

    public static McpStdioTransport Start(
        string command,
        IEnumerable<string>? args = null,
        IReadOnlyDictionary<string, string?>? env = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var info = new ProcessStartInfo
        {
            FileName = command,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (args is not null)
        {
            foreach (var arg in args)
            {
                info.ArgumentList.Add(arg);
            }
        }
        if (env is not null)
        {
            foreach (var pair in env)
            {
                info.Environment[pair.Key] = pair.Value;
            }
        }
        var process = StartProcess(info);
        _ = DrainErrorsAsync(process);
        return new McpStdioTransport(process);
    }

    private static Process StartProcess(ProcessStartInfo info)
    {
        var process = Process.Start(info)
                      ?? throw new McpException($"could not start MCP process '{info.FileName}'");
        return process;
    }

    private static async Task DrainErrorsAsync(Process process)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is not null)
            {
                // Drain stderr so a chatty server cannot block its pipe.
            }
        }
        catch (Exception)
        {
            // Process exited or pipe closed.
        }
    }

    public async ValueTask<JsonElement> SendRequestAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = Interlocked.Increment(ref _nextId);
            var payload = new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            };
            await WriteLineAsync(payload, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                var line = await _output.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    throw new McpException($"MCP process ended before responding to '{method}'");
                }
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }
                using (document)
                {
                    var root = document.RootElement;
                    if (!root.TryGetProperty("id", out var responseId) ||
                        responseId.ValueKind != JsonValueKind.Number ||
                        !responseId.TryGetInt64(out var parsedId) ||
                        parsedId != id)
                    {
                        continue;
                    }
                    if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                    {
                        var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                            ? m.GetString() ?? "MCP error"
                            : "MCP error";
                        int? code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number &&
                                    c.TryGetInt32(out var parsed) ? parsed : null;
                        var data = error.TryGetProperty("data", out var d) ? d.GetRawText() : null;
                        throw new McpException($"MCP '{method}': {message}", code, data);
                    }
                    return root.TryGetProperty("result", out var result)
                        ? result.Clone()
                        : root.Clone();
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask SendNotificationAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteLineAsync(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters,
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask WriteLineAsync(object payload, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(payload, Reactifact.JsonDefaults.Options);
        await _input.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _input.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _input.Close();
                if (!_process.WaitForExit(250))
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception)
        {
            // Best-effort process cleanup.
        }
        finally
        {
            _process.Dispose();
            _gate.Dispose();
            _error.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
