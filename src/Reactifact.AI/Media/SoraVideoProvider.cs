using System.Text.Json;
namespace Reactifact.AI;
/// <summary>OpenAI Sora video provider (<c>POST /videos</c>, <c>GET /videos/{id}</c>).</summary>
public sealed class SoraVideoProvider : VideoProvider
{
    /// <summary>Creates a Sora provider.</summary>
    public SoraVideoProvider(string? apiKey = null, string model = "sora-1", string baseUrl = "https://api.openai.com/v1",
        double timeout = 300.0, string authHeader = "Authorization", string? authScheme = "Bearer",
        int retryAttempts = 3, HttpClient? httpClient = null)
        : base(baseUrl, apiKey, model, timeout, authHeader, authScheme, retryAttempts: retryAttempts, httpClient: httpClient) { }
    /// <inheritdoc />
    public override async ValueTask<string> GenerateAsync(string prompt, string? size = null, double? duration = null,
        string? quality = null, string? image = null, string? ratio = null, int? height = null, int? width = null,
        string? negativePrompt = null, double? guidanceScale = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var payload = new Dictionary<string, object?> { ["model"] = Model, ["prompt"] = prompt };
        if (size is not null) payload["size"] = size;
        if (duration is not null) payload["duration"] = duration;
        if (quality is not null) payload["quality"] = quality;
        using var doc = await SendJsonWithRetryAsync("POST", $"{BaseUrl}/videos", payload, cancellationToken).ConfigureAwait(false);
        return String(doc.RootElement, "id") ?? throw new InvalidOperationException("video provider response is missing 'id'");
    }
    /// <inheritdoc />
    public override async ValueTask<VideoResult> FetchAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        using var doc = await SendJsonWithRetryAsync("GET", $"{BaseUrl}/videos/{taskId}", null, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var output = root.TryGetProperty("output", out var outEl) && outEl.ValueKind == JsonValueKind.Object ? outEl : default;
        return new VideoResult
        {
            Id = taskId,
            Status = MapStatus(String(root, "status")),
            Url = output.ValueKind == JsonValueKind.Object ? String(output, "url") : null,
            Error = output.ValueKind == JsonValueKind.Object ? String(output, "error") ?? String(root, "error") : String(root, "error"),
            Extra = root.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()),
        };
    }
}
