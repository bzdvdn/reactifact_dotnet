using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>
/// Record/replay wrapper for an <see cref="IChatClient"/>. When the recording
/// file is missing, calls go to the inner client and each request/response pair
/// is appended as a JSON line. When the file exists, responses are replayed
/// without calling the inner client and requests are compared with the
/// recording (a mismatch throws). Only text responses are recorded.
/// </summary>
public sealed class ReplayChatClient : IChatClient
{
    private readonly IChatClient _inner;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<ReplayEntry> _entries = [];
    private int _index;

    /// <summary>Opens a recording or replay file.</summary>
    /// <param name="inner">Client used while recording.</param>
    /// <param name="path">Path to the JSON-lines recording file.</param>
    /// <param name="recordIfMissing">Record when the file does not exist; when false a missing file throws.</param>
    public ReplayChatClient(IChatClient inner, string path, bool recordIfMissing = true)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _inner = inner;
        _path = Path.GetFullPath(path);
        if (File.Exists(_path) && new FileInfo(_path).Length > 0)
        {
            IsReplaying = true;
            foreach (var line in File.ReadLines(_path))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                var entry = JsonSerializer.Deserialize<ReplayEntry>(line, JsonDefaults.Options)
                            ?? throw new InvalidOperationException("replay file contains an empty entry");
                _entries.Add(entry);
            }
        }
        else if (!recordIfMissing)
        {
            throw new FileNotFoundException($"replay recording not found: {_path}", _path);
        }
    }

    /// <summary>True when responses are replayed from an existing recording.</summary>
    public bool IsReplaying { get; }

    /// <summary>Number of recorded or replayed turns available in the file.</summary>
    public int RecordedTurns => _entries.Count;

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var list = messages.ToArray();
        var fingerprint = Fingerprint(list);
        if (IsReplaying)
        {
            if (_index >= _entries.Count)
            {
                throw new InvalidOperationException($"replay exhausted at turn {_index}");
            }
            var entry = _entries[_index];
            if (!string.Equals(entry.Request, fingerprint, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"replay mismatch at turn {_index}: request differs from the recording");
            }
            _index++;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, entry.Response));
        }

        var response = await _inner.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
        var recorded = new ReplayEntry(fingerprint, response.Text ?? "");
        var line = JsonSerializer.Serialize(recorded, JsonDefaults.Options);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
            _entries.Add(recorded);
        }
        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(IChatClient)
            ? this
            : IsReplaying
                ? null
                : _inner.GetService(serviceType, serviceKey);

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();

    private static string Fingerprint(IReadOnlyList<ChatMessage> messages)
    {
        var payload = messages.Select(message => new Dictionary<string, object?>
        {
            ["role"] = message.Role.Value,
            ["text"] = message.Text,
        }).ToArray();
        return JsonSerializer.Serialize(payload, JsonDefaults.Options);
    }

    private sealed record ReplayEntry(string Request, string Response);
}
