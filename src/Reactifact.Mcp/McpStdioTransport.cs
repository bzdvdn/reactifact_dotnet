using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Reactifact.Mcp;

internal sealed class McpStdioTransport : IMcpTransport
{
    private const int MaxLineChars = 16 * 1024 * 1024;
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TextWriter _input;
    private readonly BoundedLineReader _lines;
    private readonly StreamReader _error;
    private readonly TimeSpan _requestTimeout;
    private long _nextId;
    private bool _disposed;

    private McpStdioTransport(Process process, TimeSpan requestTimeout)
    {
        _process = process;
        _input = process.StandardInput;
        _lines = new BoundedLineReader(process.StandardOutput, MaxLineChars);
        _error = process.StandardError;
        _requestTimeout = requestTimeout;
    }

    public static McpStdioTransport Start(
        string command,
        IEnumerable<string>? args = null,
        IReadOnlyDictionary<string, string?>? env = null,
        TimeSpan? requestTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var timeout = requestTimeout ?? TimeSpan.FromMinutes(2);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), "requestTimeout must be positive");
        }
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
        return new McpStdioTransport(process, timeout);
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
            var buffer = new char[4096];
            while (await process.StandardError.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
                // Drain and discard raw chunks so a chatty server cannot block its pipe
                // or force unbounded line allocation on the client.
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
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_requestTimeout);
        var token = timeoutCts.Token;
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
            await WriteLineAsync(payload, token).ConfigureAwait(false);
            while (true)
            {
                var line = await _lines.ReadLineAsync(token).ConfigureAwait(false);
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
                        !responseId.TryGetInt64(out var parsedId))
                    {
                        // Notifications (no id) and responses to previous timed-out
                        // requests are ignored; they must not break the current wait.
                        continue;
                    }
                    if (parsedId != id && root.TryGetProperty("method", out _))
                    {
                        // Server-initiated request: answer with a JSON-RPC error so a
                        // compliant server does not block waiting for client capabilities.
                        await WriteLineAsync(new Dictionary<string, object?>
                        {
                            ["jsonrpc"] = "2.0",
                            ["id"] = responseId.Clone(),
                            ["error"] = new Dictionary<string, object?>
                            {
                                ["code"] = -32601,
                                ["message"] = "Method not found",
                            },
                        }, token).ConfigureAwait(false);
                        continue;
                    }
                    if (parsedId != id)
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
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP request '{method}' timed out after {_requestTimeout}");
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
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_requestTimeout);
        try
        {
            await WriteLineAsync(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters,
            }, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"MCP notification '{method}' timed out after {_requestTimeout}");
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
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }
        _disposed = true;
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

    /// <summary>Reads newline-delimited text with a hard per-line character cap.</summary>
    private sealed class BoundedLineReader
    {
        private readonly TextReader _reader;
        private readonly char[] _buffer;
        private readonly int _maxLineChars;
        private int _start;
        private int _count;

        public BoundedLineReader(TextReader reader, int maxLineChars)
        {
            _reader = reader;
            _maxLineChars = maxLineChars;
            _buffer = new char[8192];
        }

        public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_count > 0)
                {
                    var newline = Array.IndexOf(_buffer, '\n', _start, _count);
                    if (newline >= 0)
                    {
                        line.Append(_buffer, _start, newline - _start);
                        var consumed = newline - _start + 1;
                        _start += consumed;
                        _count -= consumed;
                        if (_count == 0)
                        {
                            _start = 0;
                        }
                        if (line.Length > 0 && line[^1] == '\r')
                        {
                            line.Length--;
                        }
                        if (line.Length > _maxLineChars)
                        {
                            throw new McpException($"MCP message exceeds the {_maxLineChars} character limit");
                        }
                        return line.ToString();
                    }
                    line.Append(_buffer, _start, _count);
                    if (line.Length > _maxLineChars)
                    {
                        throw new McpException($"MCP message exceeds the {_maxLineChars} character limit");
                    }
                    _start = 0;
                    _count = 0;
                }
                var read = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
                }
                _count = read;
            }
        }
    }
}
