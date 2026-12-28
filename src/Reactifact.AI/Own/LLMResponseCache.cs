using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>In-memory exact-match LLM response cache.</summary>
public sealed class InMemoryLLMResponseCache : ILLMResponseCache
{
    private readonly ConcurrentDictionary<string, string> _entries = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool TryGet(string key, out string value) => _entries.TryGetValue(key, out value!);

    /// <inheritdoc />
    public void Set(string key, string value) => _entries[key] = value;
}

/// <summary>Exact-match caching wrapper over an <see cref="ILLMProvider"/>.</summary>
public sealed class CachingLLMProvider(
    ILLMProvider inner,
    ILLMResponseCache cache) : ILLMProvider
{
    private int _hits;
    private int _misses;

    /// <summary>Number of completed-request cache hits.</summary>
    public int CacheHits => Volatile.Read(ref _hits);

    /// <summary>Number of completed-request cache misses.</summary>
    public int CacheMisses => Volatile.Read(ref _misses);

    /// <summary>Wrapped provider used on cache misses.</summary>
    public ILLMProvider Inner => inner;

    /// <summary>Backing cache.</summary>
    public ILLMResponseCache Cache => cache;

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = CacheKey(request);
        if (cache.TryGet(key, out var cached))
        {
            try
            {
                var restored = JsonSerializer.Deserialize<LLMResponse>(cached, JsonDefaults.Options);
                if (restored is not null)
                {
                    Interlocked.Increment(ref _hits);
                    return restored;
                }
            }
            catch (JsonException)
            {
                // Corrupt cache entry: fall through to the provider.
            }
        }
        Interlocked.Increment(ref _misses);
        var response = await inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        cache.Set(key, JsonSerializer.Serialize(response, JsonDefaults.Options));
        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in inner.StreamAsync(request, cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <summary>Builds the stable cache key for a request.</summary>
    public static string CacheKey(LLMRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = new
        {
            model = request.Model,
            systemPrompt = request.SystemPrompt,
            temperature = request.Temperature,
            maxOutputTokens = request.MaxOutputTokens,
            responseFormat = request.ResponseFormat?.GetRawText(),
            messages = request.Messages.Select(message => new
            {
                role = message.Role.ToString(),
                content = message.Content,
                toolCallId = message.ToolCallId,
                name = message.Name,
                toolCalls = message.ToolCalls?.Select(call => new
                {
                    id = call.Id,
                    name = call.Name,
                    arguments = call.ArgumentsJson,
                }),
            }),
            tools = request.Tools.Select(tool => new
            {
                name = tool.Name,
                description = tool.Description,
                parametersSchema = tool.ParametersSchema,
                group = tool.Group,
                tags = tool.Tags,
                destructive = tool.Destructive,
                requiresApproval = tool.RequiresApproval,
                title = tool.Title,
                keywords = tool.Keywords,
                whenToUse = tool.WhenToUse,
                mutating = tool.Mutating,
            }),
        };
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }
}

/// <summary>Extension helpers for wrapping providers with exact-match caching.</summary>
public static class LLMCacheExtensions
{
    /// <summary>Wraps a provider with an exact-match cache; returns it unchanged when already cached or cache is null.</summary>
    public static ILLMProvider WithCaching(this ILLMProvider provider, ILLMResponseCache? cache)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (cache is null || provider is CachingLLMProvider)
        {
            return provider;
        }
        return new CachingLLMProvider(provider, cache);
    }
}
