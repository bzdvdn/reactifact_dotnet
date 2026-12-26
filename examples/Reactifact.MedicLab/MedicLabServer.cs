using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact.AspNetCore;

namespace Reactifact.MedicLabExample;

/// <summary>ASP.NET Core host for the interactive hypothesis laboratory.</summary>
public static class MedicLabServer
{
    /// <summary>Builds the web app with chat, HITL steering and traces.</summary>
    public static WebApplication BuildWebApplication(
        string? url = null,
        ITraceStore? traceStore = null,
        ISessionStore? sessionStore = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        var web = builder.Build();
        var traces = traceStore ?? new InMemoryTraceStore();
        var sessions = sessionStore ?? new InMemorySessionStore();
        var app = MedicLabExample.BuildApplication(interactive: true, traceStore: traces);

        web.MapReactifactTracePages(
            traces,
            title: "MedicLab traces",
            traceColumns:
            [
                new TraceColumn
                {
                    Label = "Question",
                    Type = ArtifactTypes.IdOf(typeof(Question)),
                    Field = "text",
                    Direction = TraceColumnDirection.Read,
                    Scope = TraceColumnScope.Session,
                },
                new TraceColumn
                {
                    Label = "Answer",
                    Type = ArtifactTypes.IdOf(typeof(ResearchReport)),
                    Field = "answer",
                    Scope = TraceColumnScope.Session,
                },
            ],
            requireAuthorization: false);
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = sessions,
            SeedFactory = message => new Question(message),
            ReplyFactory = MedicLabChat.Reply,
            PendingAnswerFactory = MedicLabChat.PendingAnswer,
            DataFactory = result => MedicLabChat.State(result),
            HistoryFactory = context => MedicLabChat.History(context),
            RequireAuthorization = false,
        });
        web.MapGet("/", () => Results.Content(RenderIndex(), "text/html; charset=utf-8"));
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        return web;
    }

    private static string RenderIndex() => """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>medic-lab · reactifact</title>
        <style>body{margin:0;background:#10151a;color:#e6edf3;font:15px/1.55 system-ui,sans-serif}
        main{max-width:860px;margin:0 auto;padding:36px 20px}h1{margin:0 0 8px}p,a{color:#ff9d5c}
        textarea{width:100%;box-sizing:border-box;min-height:72px;background:#182129;color:#e6edf3;border:1px solid #26313c;border-radius:8px;padding:10px;font:inherit}
        button{background:#ff9d5c;border:0;border-radius:8px;padding:10px 18px;font-weight:600;cursor:pointer;margin-top:8px}
        pre{white-space:pre-wrap;background:#182129;border:1px solid #26313c;border-radius:8px;padding:12px;margin-top:14px}
        .muted{color:#8b98a5}</style></head><body><main>
        <h1>medic-lab · reactifact</h1>
        <p class="muted">Ask a question, then deepen hypotheses by number or reply <code>stop</code> for the report. <a href="/traces">traces</a></p>
        <textarea id="q" placeholder="Does vitamin D supplementation prevent colds?"></textarea>
        <button id="send">Send</button><pre id="out"></pre>
        <script>
        const out=document.getElementById('out');
        document.getElementById('send').onclick=async()=>{
          const q=document.getElementById('q').value.trim();if(!q)return;
          out.textContent='…';
          try{const res=await fetch('/api/chat',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({message:q,session_id:'web'})});
            const data=await res.json();
            out.textContent=data.waiting?(data.pendingQuestion||data.pending_question||''):(data.reply||data.error||JSON.stringify(data));
          }catch(e){out.textContent='Request failed.';}
        };
        </script></main></body></html>
        """;
}
