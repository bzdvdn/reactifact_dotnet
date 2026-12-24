using System.Text.Json;
namespace Reactifact.AI;
/// <summary>Luma Dream Machine video provider (<c>POST /generations</c>, <c>GET /generations/{id}</c>).</summary>
public sealed class LumaVideoProvider : VideoProvider
{
    /// <summary>Creates a Luma provider.</summary>
    public LumaVideoProvider(string? apiKey = null, string model = "ray-2", string baseUrl = "https://api.lumalabs.ai/dream-machine/v1",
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
        if (image is not null) payload["promptImage"] = image;
        if (duration is not null) payload["duration"] = duration;
        using var doc = await SendJsonWithRetryAsync("POST", $"{BaseUrl}/generations", payload, cancellationToken).ConfigureAwait(false);
        return String(doc.RootElement, "id") ?? throw new InvalidOperationException("video provider response is missing 'id'");
    }
    /// <inheritdoc />
    public override async ValueTask<VideoResult> FetchAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        using var doc = await SendJsonWithRetryAsync("GET", $"{BaseUrl}/generations/{taskId}", null, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var assets = root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Object ? assetsEl : default;
        return new VideoResult
        {
            Id = taskId,
            Status = MapStatus(String(root, "state")),
            Url = assets.ValueKind == JsonValueKind.Object ? String(assets, "video") : null,
            Error = String(root, "failure_reason"),
            Extra = root.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()),
        };
    }
}
