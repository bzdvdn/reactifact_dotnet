namespace Reactifact.AspNetCore;

/// <summary>Embedded single-page dashboard for traces and contracts (no external assets).</summary>
internal static class DashboardHtml
{
    public const string Content = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <title>Reactifact dashboard</title>
        <style>
        body { margin:0; font:14px/1.45 system-ui,sans-serif; background:#0f1115; color:#e6e6e6; }
        header { padding:12px 18px; border-bottom:1px solid #262a33; display:flex; gap:16px; align-items:center; }
        h1 { font-size:16px; margin:0; font-weight:600; }
        button { background:#1b2030; color:#e6e6e6; border:1px solid #30384a; border-radius:6px; padding:6px 10px; cursor:pointer; }
        button.active { background:#2a3550; border-color:#4b63a0; }
        main { display:grid; grid-template-columns:320px 1fr; height:calc(100vh - 52px); }
        aside { border-right:1px solid #262a33; overflow:auto; padding:10px; }
        .item { padding:8px; border-radius:6px; cursor:pointer; margin-bottom:4px; }
        .item:hover, .item.sel { background:#1b2030; }
        .muted { color:#8b93a7; font-size:12px; }
        pre { margin:0; padding:14px; overflow:auto; height:100%; box-sizing:border-box; white-space:pre-wrap; }
        </style>
        </head>
        <body>
        <header>
          <h1>Reactifact</h1>
          <button id="tab-traces" class="active">Traces</button>
          <button id="tab-contracts">Contracts</button>
          <span id="status" class="muted"></span>
        </header>
        <main>
          <aside id="list"></aside>
          <pre id="detail">Select a trace or open Contracts.</pre>
        </main>
        <script>
        const base = location.pathname.replace(/\/ui$/, '');
        const listEl = document.getElementById('list');
        const detailEl = document.getElementById('detail');
        const statusEl = document.getElementById('status');
        let tab = 'traces', traces = [];
        const fmt = v => JSON.stringify(v, null, 2);
        function renderList() {
          listEl.innerHTML = '';
          if (tab === 'contracts') { listEl.innerHTML = '<div class="muted">Wiring contract</div>'; return; }
          traces.forEach((t, i) => {
            const div = document.createElement('div');
            div.className = 'item';
            div.innerHTML = `<div>${t.flow} · <b>${t.outcome}</b></div><div class="muted">${t.id} · runs ${t.runs} · errors ${t.errors} · ${Math.round(t.durationMs)}ms</div>`;
            div.onclick = () => {
              document.querySelectorAll('.item').forEach(e => e.classList.remove('sel'));
              div.classList.add('sel');
              detailEl.textContent = fmt(t);
            };
            listEl.appendChild(div);
          });
        }
        async function loadTraces() {
          statusEl.textContent = 'loading...';
          try {
            const res = await fetch(base + '/traces');
            traces = await res.json();
            traces = traces.slice().reverse();
            renderList();
            detailEl.textContent = traces.length ? fmt(traces[0]) : 'No traces yet.';
            statusEl.textContent = traces.length + ' trace(s)';
          } catch (e) { statusEl.textContent = 'error: ' + e; }
        }
        async function loadContracts() {
          statusEl.textContent = 'loading...';
          try {
            const res = await fetch(base + '/contracts');
            detailEl.textContent = fmt(await res.json());
            statusEl.textContent = 'wiring';
            renderList();
          } catch (e) { statusEl.textContent = 'error: ' + e; }
        }
        document.getElementById('tab-traces').onclick = () => {
          tab = 'traces'; document.getElementById('tab-traces').classList.add('active');
          document.getElementById('tab-contracts').classList.remove('active'); loadTraces();
        };
        document.getElementById('tab-contracts').onclick = () => {
          tab = 'contracts'; document.getElementById('tab-contracts').classList.add('active');
          document.getElementById('tab-traces').classList.remove('active'); loadContracts();
        };
        loadTraces();
        </script>
        </body>
        </html>
        """;
}
