using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
namespace Reactifact.A2A;
/// <summary>Maps an ASP.NET Core A2A router serving Agent Card + JSON-RPC endpoints.</summary>
public static class A2AEndpointExtensions
{
    /// <summary>Maps agent card, JSON-RPC <c>message/send</c>, <c>message/stream</c>, <c>tasks/get</c> and <c>tasks/cancel</c>.</summary>
    public static RouteGroupBuilder MapA2A(this IEndpointRouteBuilder endpoints, Application application, Action<A2AOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(application);
        var options = new A2AOptions();
        configure?.Invoke(options);
        if (options.MaxTasks < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(configure), "MaxTasks must be positive");
        }
        if (options.MaxRequestBodyBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(configure), "MaxRequestBodyBytes cannot be negative");
        }
        var prefix = options.Prefix.Trim();
        if (prefix.Length > 0 && !prefix.StartsWith('/')) prefix = "/" + prefix;
        prefix = prefix.TrimEnd('/');
        var group = endpoints.MapGroup(prefix);
        if (ShouldRequireAuthorization(endpoints, options.RequireAuthorization))
        {
            group.RequireAuthorization();
        }
        var store = new TaskStore(application, options);
        group.MapGet("/.well-known/agent-card.json", (HttpContext context) => Results.Json(store.Card(context), JsonDefaults.Options));
        group.MapGet("/.well-known/agent.json", (HttpContext context) => Results.Json(store.Card(context), JsonDefaults.Options));
        group.MapPost("/", async (HttpContext context) =>
        {
            if (options.MaxRequestBodyBytes > 0)
            {
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
                {
                    feature.MaxRequestBodySize = options.MaxRequestBodyBytes;
                }
                if (context.Request.ContentLength is { } length && length > options.MaxRequestBodyBytes)
                {
                    return Results.Json(
                        JSONRPCResponse.Fail(null, A2AErrorCode.InvalidRequest, "request body too large"),
                        JsonDefaults.Options,
                        statusCode: StatusCodes.Status413PayloadTooLarge);
                }
            }
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                return Results.Json(JSONRPCResponse.Fail(null, A2AErrorCode.ParseError, "invalid JSON-RPC request"), JsonDefaults.Options);
            }
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("method", out var methodElement) ||
                    methodElement.ValueKind != JsonValueKind.String)
                {
                    return Results.Json(JSONRPCResponse.Fail(null, A2AErrorCode.ParseError, "invalid JSON-RPC request"), JsonDefaults.Options);
                }
                var id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : (object?)null;
                var method = methodElement.GetString()!;
                var parameters = root.TryGetProperty("params", out var paramsElement) ? paramsElement : default;
                try
                {
                    if (method == "message/stream")
                    {
                        var send = ParseSend(parameters);
                        var record = store.RecordFor(send.Message);
                        record.History.Add(send.Message);
                        record.State = "working";
                        context.Response.ContentType = "text/event-stream";
                        await WriteSseAsync(context.Response, JSONRPCResponse.Ok(id, store.TaskOf(record)), context.RequestAborted).ConfigureAwait(false);
                        await store.ExecuteAsync(record, send.Message.Text, context.RequestAborted).ConfigureAwait(false);
                        await WriteSseAsync(context.Response, JSONRPCResponse.Ok(id, store.TaskOf(record)), context.RequestAborted).ConfigureAwait(false);
                        return Results.Empty;
                    }
                    if (method == "message/send")
                    {
                        var send = ParseSend(parameters);
                        var record = store.RecordFor(send.Message);
                        record.History.Add(send.Message);
                        await store.ExecuteAsync(record, send.Message.Text, context.RequestAborted).ConfigureAwait(false);
                        return Results.Json(JSONRPCResponse.Ok(id, store.TaskOf(record)), JsonDefaults.Options);
                    }
                    if (method is "tasks/get" or "tasks/cancel")
                    {
                        var taskId = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("id", out var taskIdElement)
                            ? taskIdElement.GetString() ?? ""
                            : "";
                        var ok = method == "tasks/get" ? store.Get(taskId) : store.Cancel(taskId);
                        if (!ok)
                        {
                            return Results.Json(JSONRPCResponse.Fail(id, A2AErrorCode.TaskNotFound, "task not found"), JsonDefaults.Options);
                        }
                        return Results.Json(JSONRPCResponse.Ok(id, store.TaskOf(store.Record(taskId)!)), JsonDefaults.Options);
                    }
                    return Results.Json(JSONRPCResponse.Fail(id, A2AErrorCode.MethodNotFound, $"unknown method '{method}'"), JsonDefaults.Options);
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
                {
                    return Results.Json(JSONRPCResponse.Fail(id, A2AErrorCode.InvalidParams, ex.Message), JsonDefaults.Options);
                }
            }
        });
        return group;
    }

    private static bool ShouldRequireAuthorization(IEndpointRouteBuilder endpoints, bool? explicitRequirement)
    {
        if (explicitRequirement is { } requested)
        {
            if (requested && endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is null)
            {
                throw new InvalidOperationException(
                    "RequireAuthorization was requested but ASP.NET Core authorization services are not registered; " +
                    "call builder.Services.AddAuthorization() and configure authentication first.");
            }
            return requested;
        }
        return endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is not null;
    }

    private static A2AMessageSendParams ParseSend(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("message", out var messageElement))
        {
            throw new JsonException("message/send requires params.message");
        }
        return new A2AMessageSendParams
        {
            Message = messageElement.Deserialize<A2AMessage>(JsonDefaults.Options)
                ?? throw new JsonException("params.message is invalid"),
        };
    }

    private static async Task WriteSseAsync(HttpResponse response, JSONRPCResponse payload, CancellationToken cancellationToken)
    {
        var line = "data: " + JsonSerializer.Serialize(payload, JsonDefaults.Options) + "\n\n";
        await response.WriteAsync(line, cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class TaskRecord
    {
        public required string Id { get; init; }
        public required string ContextId { get; init; }
        public required Context Context { get; init; }
        public string SeedId { get; set; } = "";
        public string PendingId { get; set; } = "";
        public string State { get; set; } = "submitted";
        public List<A2AMessage> History { get; } = [];
        public List<A2AArtifact> Artifacts { get; } = [];
        public A2AMessage? StatusMessage { get; set; }
    }

    private sealed class TaskStore(Application application, A2AOptions options)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, TaskRecord> _tasks = new(StringComparer.Ordinal);

        public AgentCard Card(HttpContext context)
        {
            var request = context.Request;
            var baseUrl = $"{request.Scheme}://{request.Host}{options.Prefix}";
            var endpoint = options.Url ?? baseUrl.TrimEnd('/') + "/";
            var wiring = application.Pipeline.Wiring();
            var skillId = wiring.Outputs.Select(o => o.SourceNode).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? application.Name;
            var version = options.Version ?? typeof(A2AEndpointExtensions).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.1.0";
            return new AgentCard
            {
                Name = options.Name,
                Description = options.Description,
                Url = endpoint,
                Version = version,
                Capabilities = new AgentCapabilities { Streaming = true },
                Skills = [new AgentSkill { Id = skillId, Name = skillId, Description = application.Name }],
            };
        }

        public TaskRecord RecordFor(A2AMessage message)
        {
            lock (_gate)
            {
                if (!string.IsNullOrEmpty(message.TaskId) && _tasks.TryGetValue(message.TaskId, out var existing))
                {
                    return existing;
                }
                var record = new TaskRecord
                {
                    Id = string.IsNullOrEmpty(message.TaskId) ? Guid.NewGuid().ToString("N") : message.TaskId,
                    ContextId = string.IsNullOrEmpty(message.ContextId) ? Guid.NewGuid().ToString("N") : message.ContextId,
                    Context = options.ContextFactory?.Invoke() ?? new Context(application.Resources),
                };
                _tasks[record.Id] = record;
                if (_tasks.Count > options.MaxTasks)
                {
                    var evict = _tasks.Values.FirstOrDefault(t => t.State is "completed" or "canceled" or "failed" or "rejected")
                                ?? _tasks.Values.First();
                    if (evict.Id != record.Id) _tasks.Remove(evict.Id);
                }
                return record;
            }
        }

        public async Task ExecuteAsync(TaskRecord record, string text, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrEmpty(record.PendingId))
            {
                record.Context.ResolveQuestion(record.PendingId, text);
                record.PendingId = "";
            }
            else
            {
                record.SeedId = (options.CreateMessage ?? A2AHelpers.DefaultCreateMessage)(record.Context, text);
            }
            await application.RunAsync(record.Context, options.Budget, cancellationToken).ConfigureAwait(false);
            var pending = record.Context.LatestPendingQuestion();
            if (pending is not null)
            {
                record.PendingId = pending.Id;
                record.State = "input-required";
                record.StatusMessage = A2AHelpers.ReplyMessage(pending.Data.Question, record.Id, record.ContextId);
                return;
            }
            record.State = "completed";
            var reply = (options.Reply ?? A2AHelpers.DefaultReply)(record.Context, record.SeedId);
            record.StatusMessage = A2AHelpers.ReplyMessage(reply, record.Id, record.ContextId);
            record.Artifacts.Clear();
            record.Artifacts.Add(A2AHelpers.ArtifactFromText(reply, $"{record.Id}:artifact"));
            record.History.Add(record.StatusMessage);
        }

        public A2ATask TaskOf(TaskRecord record) => new()
        {
            Id = record.Id,
            ContextId = record.ContextId,
            Status = new A2ATaskStatus { State = record.State, Message = record.StatusMessage },
            Artifacts = record.Artifacts.ToArray(),
            History = record.History.ToArray(),
        };

        public TaskRecord? Record(string id)
        {
            lock (_gate)
            {
                return _tasks.GetValueOrDefault(id);
            }
        }

        public bool Get(string id) => Record(id) is not null;

        public bool Cancel(string id)
        {
            lock (_gate)
            {
                if (!_tasks.TryGetValue(id, out var record)) return false;
                if (record.State is not ("completed" or "canceled" or "failed" or "rejected"))
                {
                    record.State = "canceled";
                    record.PendingId = "";
                }
                return true;
            }
        }
    }
}
