using System.Text.Json;
namespace Reactifact.AI;
/// <summary>Runway ML video provider (<c>POST /v1/videos</c>, <c>GET /v1/videos/{id}</c>).</summary>
public sealed class RunwayVideoProvider : VideoProvider
{
    /// <summary>Creates a Runway provider.</summary>
    public RunwayVideoProvider(string? apiKey = null, string model = "gen3a_turbo", string baseUrl = "https://api.dev.runwayml.com/v1",
        double timeout = 300.0, string authHeader = "Authorization", string? authScheme = "Bearer",
        int retryAttempts = 3, HttpClient? httpClient = null)
        : base(baseUrl, apiKey, model, timeout, authHeader, authScheme, retryAttempts: retryAttempts, httpClient: httpClient) { }
    /// <inheritdoc />
    public override async ValueTask<string> GenerateAsync(string prompt, string? size = null, double? duration = null,
        string? quality = null, string? image = null, string? ratio = null, int? height = null, int? width = null,
        string? negativePrompt = null, double? guidanceScale = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var payload = new Dictionary<string, object?> { ["model"] = Model, ["promptText"] = prompt };
        if (image is not null) payload["promptImage"] = image;
        if (ratio is not null) payload["ratio"] = ratio;
        if (duration is not null) payload["duration"] = duration;
        using var doc = await SendJsonWithRetryAsync("POST", $"{BaseUrl}/v1/videos", payload, cancellationToken).ConfigureAwait(false);
        return String(doc.RootElement, "id") ?? throw new InvalidOperationException("video provider response is missing 'id'");
    }
    /// <inheritdoc />
    public override async ValueTask<VideoResult> FetchAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        using var doc = await SendJsonWithRetryAsync("GET", $"{BaseUrl}/v1/videos/{taskId}", null, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var output = root.TryGetProperty("output", out var outEl) && outEl.ValueKind == JsonValueKind.Object ? outEl : default;
        return new VideoResult
        {
            Id = taskId,
            Status = MapStatus(String(root, "status")),
            Url = output.ValueKind == JsonValueKind.Object ? String(output, "url") : null,
            Error = output.ValueKind == JsonValueKind.Object ? String(output, "error") : null,
            Extra = root.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()),
        };
    }
}
