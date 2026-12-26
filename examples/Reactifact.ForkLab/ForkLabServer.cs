using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact.AI;

namespace Reactifact.ForkLabExample;

/// <summary>ASP.NET Core SSE host for the fork → merge → evaluate demo.</summary>
public static class ForkLabServer
{
    /// <summary>Fallback reply when the pipeline produces no answer.</summary>
    public const string FallbackReply = "Failed to process the request. Try again.";

    /// <summary>Builds the web app with the SSE endpoint and a small offline UI.</summary>
    public static WebApplication BuildWebApplication(
        string? url = null,
        ILLMProvider? provider = null,
        bool detectEnvironment = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        if (provider is null && detectEnvironment)
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: failure =>
                Console.Error.WriteLine($"LLM unavailable ({failure.Reason}); using deterministic fallback."));
        }
        var web = builder.Build();
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapPost("/api/ask/stream", (Delegate)((HttpContext context) =>
            HandleAskStreamAsync(context, provider)));
        web.MapGet("/", () => Results.Content(RenderIndex(), "text/html; charset=utf-8"));
        return web;
    }

    /// <summary>Renders a deterministic Mermaid graph of context artifacts and provenance edges.</summary>
    public static string RenderMermaid(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        static string Id(string prefix, string raw)
        {
            var builder = new StringBuilder(prefix).Append('_');
            foreach (var character in raw)
            {
                builder.Append(char.IsLetterOrDigit(character) ? character : '_');
            }
            return builder.ToString();
        }
        static string Label(string value) => value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal);

        var artifacts = context.ListAll()
            .OrderBy(artifact => artifact.Id, StringComparer.Ordinal)
            .ToArray();
        var known = artifacts.Select(artifact => artifact.Id).ToHashSet(StringComparer.Ordinal);
        var builder = new StringBuilder();
        builder.AppendLine("flowchart LR");
        foreach (var artifact in artifacts)
        {
            var label = $"{artifact.DataType.Name} {artifact.Id}";
            if (label.Length > 64)
            {
                label = label[..61] + "…";
            }
            builder.AppendLine($"  {Id("a", artifact.Id)}[\"{Label(label)}\"]");
        }
        foreach (var relation in context.Relations()
                     .Where(edge => known.Contains(edge.SourceId) && known.Contains(edge.TargetId))
                     .OrderBy(edge => edge.SourceId, StringComparer.Ordinal)
                     .ThenBy(edge => edge.RelationName, StringComparer.Ordinal)
                     .ThenBy(edge => edge.TargetId, StringComparer.Ordinal))
        {
            builder.AppendLine(
                $"  {Id("a", relation.SourceId)} -->|{Label(relation.RelationName)}| {Id("a", relation.TargetId)}");
        }
        return builder.ToString().TrimEnd();
    }

    private static async Task HandleAskStreamAsync(HttpContext context, ILLMProvider? provider)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object?> { ["error"] = "invalid JSON" },
                JsonDefaults.Options, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        string question;
        string? topic;
        using (document)
        {
            var root = document.RootElement;
            question = root.ValueKind == JsonValueKind.Object &&
                       root.TryGetProperty("message", out var message) &&
                       message.ValueKind == JsonValueKind.String
                ? message.GetString() ?? ""
                : "";
            topic = root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("topic", out var topicElement) &&
                    topicElement.ValueKind == JsonValueKind.String
                ? topicElement.GetString()
                : null;
        }
        if (string.IsNullOrWhiteSpace(question))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object?> { ["error"] = "message is required" },
                JsonDefaults.Options, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            await WriteSseAsync(context.Response, "status",
                new Dictionary<string, object?> { ["message"] = "preparing base + two forks (depth / breadth)" },
                context.RequestAborted).ConfigureAwait(false);
            await WriteSseAsync(context.Response, "status",
                new Dictionary<string, object?> { ["message"] = "depth branch: investigating…" },
                context.RequestAborted).ConfigureAwait(false);
            await WriteSseAsync(context.Response, "status",
                new Dictionary<string, object?> { ["message"] = "breadth branch: investigating…" },
                context.RequestAborted).ConfigureAwait(false);
            await WriteSseAsync(context.Response, "status",
                new Dictionary<string, object?> { ["message"] = "merging branches (three-way)…" },
                context.RequestAborted).ConfigureAwait(false);
            var merged = await ForkLabExample.RunAsync(
                question,
                topic ?? "thermal energy recovery in HVAC design",
                conflict: false,
                llm: provider,
                output: null,
                traceStore: null).ConfigureAwait(false);
            var data = ForkLabExample.ResultData(merged);
            if (string.IsNullOrWhiteSpace(data.Answer))
            {
                await WriteSseAsync(context.Response, "message",
                    new Dictionary<string, object?> { ["reply"] = FallbackReply, ["waiting"] = false },
                    context.RequestAborted).ConfigureAwait(false);
                return;
            }
            await WriteSseAsync(context.Response, "result", new Dictionary<string, object?>
            {
                ["answer"] = data.Answer,
                ["sources"] = data.Sources,
                ["splits"] = data.Splits,
                ["version"] = data.Version,
                ["evidences"] = data.Evidences,
                ["relations"] = data.Relations,
                ["mermaid"] = RenderMermaid(merged),
            }, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await WriteSseAsync(context.Response, "message",
                new Dictionary<string, object?> { ["reply"] = FallbackReply, ["waiting"] = false },
                context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static async Task WriteSseAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string RenderIndex() => """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>fork-lab · reactifact</title>
        <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
        main{max-width:860px;margin:0 auto;padding:36px 20px}h1{margin:0 0 18px}
        textarea,input{width:100%;box-sizing:border-box;background:#182129;color:#e6edf3;border:1px solid #26313c;border-radius:8px;padding:10px;font:inherit}
        textarea{min-height:72px}.row{display:flex;gap:10px;margin-top:10px}button{background:#ff9d5c;border:0;border-radius:8px;padding:10px 18px;font-weight:600;cursor:pointer}
        pre{white-space:pre-wrap;background:#182129;border:1px solid #26313c;border-radius:8px;padding:12px;margin-top:12px}
        .muted{color:#8b98a5}</style></head><body><main>
        <h1>fork-lab · reactifact</h1>
        <textarea id="q" placeholder="Which design recovers the most thermal energy?"></textarea>
        <div class="row"><input id="topic" value="thermal energy recovery in HVAC design"/><button id="run">Run forked research</button></div>
        <pre id="log" class="muted"></pre><pre id="answer" hidden></pre><pre id="sources" hidden></pre><pre id="mermaid" hidden></pre>
        <script>
        const q=document.getElementById('q'),topic=document.getElementById('topic'),run=document.getElementById('run');
        const log=document.getElementById('log'),answer=document.getElementById('answer'),sources=document.getElementById('sources'),mermaid=document.getElementById('mermaid');
        run.onclick=async()=>{if(!q.value.trim())return;run.disabled=true;log.textContent='';answer.hidden=true;sources.hidden=true;mermaid.hidden=true;
          try{const res=await fetch('/api/ask/stream',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({message:q.value,topic:topic.value})});
            const reader=res.body.getReader(),decoder=new TextDecoder();let buf='',event='message';
            while(true){const {value,done}=await reader.read();if(done)break;buf+=decoder.decode(value,{stream:true});
              const lines=buf.split('\n');buf=lines.pop();
              for(const line of lines){if(line.startsWith('event:'))event=line.slice(6).trim();
                else if(line.startsWith('data:')){const data=JSON.parse(line.slice(5));if(event==='status')log.textContent+=(data.message||'')+'\n';
                  else if(event==='result'){answer.hidden=false;sources.hidden=false;mermaid.hidden=false;answer.textContent=data.answer;sources.textContent='sources: '+(data.sources||[]).join(', ');mermaid.textContent=data.mermaid;}
                  else if(event==='message'){answer.hidden=false;answer.textContent=data.reply||'Failed.';}}}}
          }catch(e){answer.hidden=false;answer.textContent='Failed to process the request. Try again.';}finally{run.disabled=false;}};
        </script></main></body></html>
        """;
}
