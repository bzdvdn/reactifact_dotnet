using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact.AspNetCore;
using Reactifact.Sqlite;

namespace Reactifact.RepairExample;

/// <summary>ASP.NET Core host for the interactive repair assistant.</summary>
public static class RepairServer
{
    /// <summary>Builds the web app with chat, HITL design/approval and traces.</summary>
    public static WebApplication BuildWebApplication(
        string? url = null,
        string? dataDir = null,
        ITraceStore? traceStore = null,
        ISessionStore? sessionStore = null,
        string? catalogPath = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        var web = builder.Build();
        var traces = traceStore ?? (dataDir is null
            ? new InMemoryTraceStore()
            : new SqliteTraceStore(Path.Combine(dataDir, "traces.db")));
        var sessions = sessionStore ?? (dataDir is null
            ? new InMemorySessionStore()
            : new FileSessionStore(Path.Combine(dataDir, "sessions")));
        var app = RepairExample.BuildApplication(
            interactive: true,
            traceStore: traces,
            catalogPath: catalogPath);

        web.MapReactifactTracePages(
            traces,
            title: "Repair traces",
            traceColumns:
            [
                new TraceColumn
                {
                    Label = "Question",
                    Type = ArtifactTypes.IdOf(typeof(UserMsg)),
                    Field = "text",
                    Direction = TraceColumnDirection.Read,
                    Scope = TraceColumnScope.Session,
                },
                new TraceColumn
                {
                    Label = "Stage",
                    Type = ArtifactTypes.IdOf(typeof(Project)),
                    Field = "stage",
                    Direction = TraceColumnDirection.Write,
                },
                new TraceColumn
                {
                    Label = "Pending",
                    Type = ArtifactTypes.IdOf(typeof(PendingQuestion)),
                    Field = "question",
                    Direction = TraceColumnDirection.Write,
                },
                new TraceColumn
                {
                    Label = "Answer",
                    Type = ArtifactTypes.IdOf(typeof(ChatReply)),
                    Field = "text",
                    Scope = TraceColumnScope.Session,
                },
            ],
            requireAuthorization: false);
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => new UserMsg(message),
            PendingAnswerFactory = RepairChat.PendingAnswer,
            ReplyFactory = RepairChat.Reply,
            DataFactory = result => RepairChat.State(result),
            HistoryFactory = context => RepairChat.History(context),
            RequireAuthorization = false,
        });
        web.MapGet("/api/runs/{sessionId}/estimate.csv", async (string sessionId, CancellationToken cancellationToken) =>
        {
            Context? session = sessions is IAsyncSessionStore asyncStore
                ? await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false)
                : sessions.Load(sessionId);
            var project = session?.List<Project>().LastOrDefault()?.Data;
            if (project?.Estimate is null)
            {
                return Results.NotFound();
            }
            var csv = RepairServices.EstimateToCsv(project);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "smeta.csv");
        });
        web.MapGet("/", () => Results.Content(RenderIndex(), "text/html; charset=utf-8"));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        return web;
    }

    private static string RenderIndex() => """
        <!doctype html><html lang="ru"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>repair-ai · reactifact</title>
        <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
        main{max-width:860px;margin:0 auto;padding:36px 20px}h1{margin:0 0 8px}p,a{color:#ff9d5c}
        textarea{width:100%;box-sizing:border-box;min-height:80px;background:#182129;color:#e6edf3;border:1px solid #26313c;border-radius:8px;padding:10px;font:inherit}
        button{background:#ff9d5c;border:0;border-radius:8px;padding:10px 18px;font-weight:600;cursor:pointer;margin-top:8px}
        pre{white-space:pre-wrap;background:#182129;border:1px solid #26313c;border-radius:8px;padding:12px;margin-top:14px}
        .muted{color:#8b98a5}</style></head><body><main>
        <h1>repair-ai · reactifact</h1>
        <p class="muted">Опишите комнату, выберите дизайн и согласуйте смету. <a href="/traces">traces</a> · <a href="/api/runs/web/estimate.csv">смета CSV</a></p>
        <textarea id="q" placeholder="Сделай ремонт ванной 5 м², потолок 2.7 м, стиль минимализм, бюджет 30 тысяч"></textarea>
        <button id="send">Отправить</button><pre id="out"></pre>
        <script>
        const out=document.getElementById('out');
        document.getElementById('send').onclick=async()=>{
          const q=document.getElementById('q').value.trim();if(!q)return;
          out.textContent='…';
          try{const res=await fetch('/api/chat',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({message:q,session_id:'web'})});
            const data=await res.json();
            out.textContent=data.waiting?(data.pendingQuestion||data.pending_question||data.reply||''):(data.reply||data.error||JSON.stringify(data));
          }catch(e){out.textContent='Ошибка запроса.';}
        };
        </script></main></body></html>
        """;
}
