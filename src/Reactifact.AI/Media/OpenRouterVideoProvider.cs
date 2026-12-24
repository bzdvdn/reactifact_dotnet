using System.Text.Json;
namespace Reactifact.AI;
/// <summary>OpenRouter video provider (<c>POST /generations</c>, <c>GET /generations/{id}</c>).</summary>
public sealed class OpenRouterVideoProvider : VideoProvider
{
    /// <summary>Creates an OpenRouter video provider.</summary>
    public OpenRouterVideoProvider(string? apiKey = null, string model = "openai/sora-2", string baseUrl = "https://openrouter.ai/api/v1",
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
        if (negativePrompt is not null) payload["negative_prompt"] = negativePrompt;
        if (height is not null) payload["height"] = height;
        if (width is not null) payload["width"] = width;
        if (guidanceScale is not null) payload["guidance_scale"] = guidanceScale;
        using var doc = await SendJsonWithRetryAsync("POST", $"{BaseUrl}/generations", payload, cancellationToken).ConfigureAwait(false);
        return String(doc.RootElement, "id") ?? throw new InvalidOperationException("video provider response is missing 'id'");
    }
    /// <inheritdoc />
    public override async ValueTask<VideoResult> FetchAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        using var doc = await SendJsonWithRetryAsync("GET", $"{BaseUrl}/generations/{taskId}", null, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        if (root.TryGetProperty("out", out var outEl) && outEl.ValueKind == JsonValueKind.Array && outEl.GetArrayLength() > 0 &&
            outEl[0].ValueKind == JsonValueKind.Object)
        {
            var first = outEl[0];
            return new VideoResult
            {
                Id = taskId,
                Status = "completed",
                Url = String(first, "video_url") ?? String(first, "url"),
                Extra = root.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()),
            };
        }
        if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
        {
            return new VideoResult { Id = taskId, Status = "failed", Error = error.ToString() };
        }
        return new VideoResult { Id = taskId, Status = "processing" };
    }
}
