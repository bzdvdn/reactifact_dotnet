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
        :root{
          --bg:#0b0e12;--panel:#12171d;--panel2:#171d25;--line:#242c36;--text:#e7edf4;--muted:#8c9aab;--faint:#617083;
          --mint:#5eead4;--mint2:#0f766e;--mintsoft:#0d2b29;--amber:#fbbf24;--ambersoft:#3a2a10;--red:#f97c7c;--redsoft:#3c1718;
          --blue:#8b93ff;--bluesoft:#232448;--mono:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;
          --sans:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,Inter,sans-serif;
          --shadow:0 1px 2px rgba(0,0,0,.35),0 12px 40px rgba(0,0,0,.22);
        }
        *{box-sizing:border-box}
        body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 var(--sans)}
        a{color:var(--mint);text-decoration:none}
        header{display:flex;align-items:center;gap:14px;padding:12px 20px;border-bottom:1px solid var(--line);background:rgba(11,14,18,.92);backdrop-filter:blur(12px);position:sticky;top:0;z-index:10}
        .brand{display:flex;align-items:center;gap:10px;font-weight:750;letter-spacing:.2px}
        .mark{width:28px;height:28px;border-radius:9px;background:linear-gradient(135deg,var(--mint),#3b82f6);display:grid;place-items:center;color:#04110f;font-size:16px;font-weight:850}
        .brand small{display:block;color:var(--muted);font-size:10.5px;font-weight:500;letter-spacing:.45px;text-transform:uppercase}
        .tabs{display:flex;gap:6px;margin-left:12px}
        .tab{border:1px solid transparent;background:transparent;color:var(--muted);border-radius:8px;padding:6px 11px;font:inherit;font-size:12.5px;cursor:pointer}
        .tab:hover{color:var(--text);background:var(--panel)}
        .tab.active{color:var(--text);background:var(--panel2);border-color:var(--line)}
        .top-right{margin-left:auto;display:flex;align-items:center;gap:8px;color:var(--muted);font-size:12px}
        .btn{border:1px solid var(--line);background:var(--panel);color:var(--text);border-radius:8px;padding:6px 10px;font:inherit;font-size:12px;cursor:pointer}
        .btn:hover{border-color:var(--mint2);background:var(--panel2)}
        .btn.active{border-color:var(--mint2);color:var(--mint);background:var(--mintsoft)}
        main{display:grid;grid-template-columns:340px minmax(0,1fr);height:calc(100vh - 53px)}
        aside{border-right:1px solid var(--line);display:flex;flex-direction:column;min-height:0;background:#0d1116}
        .search{padding:10px;border-bottom:1px solid var(--line)}
        .search input{width:100%;padding:8px 10px;border-radius:8px;border:1px solid var(--line);background:var(--bg);color:var(--text);font:inherit;font-size:12.5px}
        .search input:focus{outline:2px solid var(--mint2);border-color:var(--mint2)}
        .list{overflow:auto;padding:8px;flex:1}
        .item{padding:10px 11px;border:1px solid transparent;border-radius:10px;cursor:pointer;margin-bottom:6px;transition:.12s}
        .item:hover{background:var(--panel);border-color:var(--line)}
        .item.sel{background:var(--panel2);border-color:var(--mint2)}
        .item-top{display:flex;align-items:center;gap:8px;justify-content:space-between}
        .item-flow{font-weight:650;font-size:13px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .badge{display:inline-flex;align-items:center;gap:4px;font:10px var(--mono);border-radius:5px;padding:2px 6px;white-space:nowrap}
        .badge.ok{color:var(--mint);background:var(--mintsoft);border:1px solid var(--mint2)}
        .badge.warn{color:var(--amber);background:var(--ambersoft);border:1px solid #5a431a}
        .badge.bad{color:var(--red);background:var(--redsoft);border:1px solid #5a2626}
        .badge.blue{color:var(--blue);background:var(--bluesoft);border:1px solid #3a3b66}
        .badge.muted{color:var(--muted);background:var(--panel);border:1px solid var(--line)}
        .muted{color:var(--muted)}.faint{color:var(--faint)}
        .item-meta{display:flex;flex-wrap:wrap;gap:7px;margin-top:6px;color:var(--muted);font-size:11px}
        .item-id{font-family:var(--mono);font-size:10.5px;color:var(--faint);margin-top:4px;overflow:hidden;text-overflow:ellipsis}
        .detail{overflow:auto;padding:20px 24px 40px}
        .hero{display:flex;flex-wrap:wrap;gap:14px;align-items:flex-start;justify-content:space-between;margin-bottom:16px}
        .hero h1{margin:0;font-size:19px;letter-spacing:-.2px}
        .hero-sub{margin-top:5px;color:var(--muted);font-size:12px;display:flex;flex-wrap:wrap;gap:8px;align-items:center}
        .hash{font-family:var(--mono);font-size:11px;color:var(--muted);background:var(--panel);border:1px solid var(--line);border-radius:6px;padding:2px 7px;cursor:pointer}
        .hash:hover{color:var(--mint);border-color:var(--mint2)}
        .stats{display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:10px;margin-bottom:16px}
        .stat{background:var(--panel);border:1px solid var(--line);border-radius:12px;padding:12px 14px;box-shadow:var(--shadow)}
        .stat .k{font-size:10px;letter-spacing:.55px;text-transform:uppercase;color:var(--faint);margin-bottom:5px}
        .stat .v{font-size:19px;font-weight:750;font-variant-numeric:tabular-nums;letter-spacing:-.3px}
        .stat .sub{font-size:11px;color:var(--muted);margin-top:2px}
        .panel{background:var(--panel);border:1px solid var(--line);border-radius:13px;box-shadow:var(--shadow);margin-bottom:14px;overflow:hidden}
        .panel-head{display:flex;align-items:center;gap:9px;padding:11px 14px;border-bottom:1px solid var(--line);font-weight:650;font-size:13px}
        .dot{width:8px;height:8px;border-radius:50%;background:var(--mint);box-shadow:0 0 0 3px var(--mintsoft)}
        .panel-body{padding:14px}
        .subtabs{display:flex;gap:6px;padding:10px 14px;border-bottom:1px solid var(--line);flex-wrap:wrap}
        .subtab{border:1px solid transparent;background:transparent;color:var(--muted);border-radius:7px;padding:5px 10px;font:inherit;font-size:12px;cursor:pointer}
        .subtab:hover{color:var(--text)}
        .subtab.active{color:var(--mint);background:var(--mintsoft);border-color:var(--mint2)}
        .gen{margin-bottom:16px}.gen:last-child{margin-bottom:0}
        .gen-title{display:flex;align-items:center;gap:8px;font-size:12px;color:var(--muted);margin-bottom:8px}
        .timeline{display:flex;flex-direction:column;gap:6px}
        .tl-row{display:grid;grid-template-columns:180px minmax(0,1fr) 74px;gap:10px;align-items:center;font-size:12px}
        .tl-name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--text)}
        .tl-name .node-kind{color:var(--faint);font-family:var(--mono);font-size:10px;margin-left:5px}
        .tl-track{position:relative;height:18px;background:#0e1319;border:1px solid var(--line);border-radius:5px;overflow:hidden}
        .tl-bar{position:absolute;top:2px;bottom:2px;border-radius:4px;background:linear-gradient(90deg,var(--mint2),var(--mint));min-width:2px;opacity:.9}
        .tl-bar.error{background:linear-gradient(90deg,#7f1d1d,var(--red))}
        .tl-bar.none{background:linear-gradient(90deg,#30384a,#64748b)}
        .tl-ms{text-align:right;font-family:var(--mono);font-size:10.5px;color:var(--muted)}
        .span-card{border:1px solid var(--line);border-radius:9px;padding:10px 12px;margin-bottom:8px;background:#0f141a}
        .span-card:last-child{margin-bottom:0}
        .span-head{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
        .span-node{font-weight:650;font-size:13px}.span-meta{color:var(--muted);font-size:11.5px}
        .kv{display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}
        .chip{font:10.5px var(--mono);border-radius:5px;padding:2px 6px;background:var(--panel2);border:1px solid var(--line);color:var(--muted)}
        .chip.ok{color:var(--mint);border-color:var(--mint2)}.chip.bad{color:var(--red);border-color:#5a2626}.chip.warn{color:var(--amber);border-color:#5a431a}
        .tool-row,.llm-row{display:grid;grid-template-columns:34px minmax(0,1fr) auto;gap:10px;align-items:center;padding:9px 0;border-bottom:1px solid var(--line)}
        .tool-row:last-child,.llm-row:last-child{border-bottom:0}
        .seq{font:10.5px var(--mono);color:var(--faint)}
        .row-main{min-width:0}.row-title{display:flex;align-items:center;gap:7px;flex-wrap:wrap;font-weight:600;font-size:12.5px}
        .row-sub{font-size:11px;color:var(--muted);margin-top:2px;overflow-wrap:anywhere}
        .row-right{text-align:right;font-family:var(--mono);font-size:11px;color:var(--muted)}
        .empty{padding:24px;text-align:center;color:var(--faint);font-size:13px}
        pre{margin:0;padding:14px;background:#0d1116;border:1px solid var(--line);border-radius:9px;overflow:auto;color:#cbd5e1;font:11.5px/1.55 var(--mono);white-space:pre-wrap;word-break:break-word}
        .contracts-grid{display:grid;grid-template-columns:minmax(0,1fr) minmax(0,1fr);gap:14px}
        @media(max-width:1000px){main{grid-template-columns:1fr;height:auto}aside{border-right:0;border-bottom:1px solid var(--line);max-height:42vh}.detail{padding:14px}.contracts-grid{grid-template-columns:1fr}}
        @media(max-width:620px){.tl-row{grid-template-columns:120px minmax(0,1fr) 58px}.top-right .hint{display:none}}
        </style>
        </head>
        <body>
        <header>
          <div class="brand"><span class="mark">R</span><span>Reactifact dashboard<small>traces · spans · tools · llm</small></span></div>
          <div class="tabs">
            <button class="tab active" id="tab-traces">Traces</button>
            <button class="tab" id="tab-contracts">Contracts</button>
          </div>
          <div class="top-right">
            <span id="status" class="hint">loading…</span>
            <button class="btn" id="refresh">Refresh</button>
            <button class="btn active" id="auto">Auto</button>
          </div>
        </header>
        <main>
          <aside id="sidebar">
            <div class="search"><input id="filter" placeholder="Filter by flow, id, outcome…" /></div>
            <div class="list" id="list"></div>
          </aside>
          <section class="detail" id="detail"><div class="empty">Select a trace or open Contracts.</div></section>
        </main>
        <script>
        const listEl = document.getElementById('list');
        const detailEl = document.getElementById('detail');
        const sidebar = document.getElementById('sidebar');
        const statusEl = document.getElementById('status');
        const filterEl = document.getElementById('filter');
        let base = location.pathname.replace(/\/ui$/, '');
        let mainTab = 'traces';
        let detailTab = 'overview';
        let traces = [];
        let selectedId = null;
        let contracts = null;
        let autoRefresh = true;
        const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
        const ms = v => { const n = Number(v || 0); return n >= 1000 ? (n / 1000).toFixed(2) + 's' : n.toFixed(n < 10 ? 1 : 0) + 'ms'; };
        const tokens = v => v == null ? '—' : Number(v).toLocaleString();
        const time = v => { try { return new Date(v).toLocaleString(); } catch (_) { return String(v || ''); } };
        const outcomeClass = o => { const s = String(o || '').toLowerCase(); return s.includes('completed') ? 'ok' : s.includes('error') || s.includes('exhausted') || s.includes('exceeded') ? 'bad' : 'warn'; };
        const shortId = id => String(id || '').slice(0, 12);
        function traceTokens(trace) {
          let p = 0, c = 0, known = false;
          for (const call of trace.llmCalls || []) { if (call.promptTokens != null) { p += call.promptTokens; known = true; } if (call.completionTokens != null) { c += call.completionTokens; known = true; } }
          return known ? { prompt: p, completion: c, total: p + c } : null;
        }
        function filteredTraces() {
          const q = (filterEl.value || '').trim().toLowerCase();
          const list = traces.slice().reverse();
          if (!q) return list;
          return list.filter(t => [t.flow, t.id, t.outcome, t.hash].some(v => String(v || '').toLowerCase().includes(q)));
        }
        function renderList() {
          const list = filteredTraces();
          listEl.innerHTML = '';
          if (!list.length) { listEl.innerHTML = '<div class="empty">No traces yet.</div>'; return; }
          for (const trace of list) {
            const tokensInfo = traceTokens(trace);
            const div = document.createElement('div');
            div.className = 'item' + (trace.id === selectedId ? ' sel' : '');
            div.innerHTML = `
              <div class="item-top"><span class="item-flow">${esc(trace.flow || 'flow')}</span><span class="badge ${outcomeClass(trace.outcome)}">${esc(trace.outcome)}</span></div>
              <div class="item-meta"><span>${ms(trace.durationMs)}</span><span>${trace.runs} runs</span><span>${trace.spans ? trace.spans.length : 0} spans</span>${trace.errors ? `<span style="color:var(--red)">${trace.errors} errors</span>` : ''}${(trace.toolCalls || []).length ? `<span>${trace.toolCalls.length} tools</span>` : ''}${(trace.llmCalls || []).length ? `<span>${trace.llmCalls.length} llm</span>` : ''}</div>
              <div class="item-id">${esc(trace.id)} · ${esc(time(trace.startedAt))}</div>`;
            div.onclick = () => { selectedId = trace.id; renderList(); renderDetail(); };
            listEl.appendChild(div);
          }
        }
        function spanBars(trace, spans) {
          const traceStart = new Date(trace.startedAt).getTime();
          let maxEnd = Math.max(1, Number(trace.durationMs || 0));
          for (const s of spans) {
            const start = new Date(s.startedAt).getTime() - traceStart;
            maxEnd = Math.max(maxEnd, (isFinite(start) ? start : 0) + Number(s.durationMs || 0));
          }
          const rows = spans.map(s => {
            const start = Math.max(0, new Date(s.startedAt).getTime() - traceStart || 0);
            const left = Math.min(98, (start / maxEnd) * 100);
            const width = Math.max(1.2, (Number(s.durationMs || 0) / maxEnd) * 100);
            const cls = !s.succeeded ? 'error' : !s.committed ? 'none' : '';
            return `<div class="tl-row" title="${esc(s.node)} · ${esc(s.outputKind || '')} · ${ms(s.durationMs)}">
              <div class="tl-name">${esc(s.node)}<span class="node-kind">${esc(s.stage || '')}${s.priority ? ' p' + s.priority : ''}</span></div>
              <div class="tl-track"><div class="tl-bar ${cls}" style="left:${left}%;width:${width}%"></div></div>
              <div class="tl-ms">${ms(s.durationMs)}</div></div>`;
          }).join('');
          return `<div class="timeline">${rows}</div>`;
        }
        function renderOverview(trace) {
          const gens = trace.generations || [];
          const spans = trace.spans || [];
          const byGen = new Map();
          for (const span of spans) { const key = span.generation || 1; if (!byGen.has(key)) byGen.set(key, []); byGen.get(key).push(span); }
          if (!spans.length) { return '<div class="empty">No node spans recorded. Enable Traces = true.</div>'; }
          const genIds = Array.from(new Set([...gens.map(g => g.generation || g.index || 1), ...byGen.keys()])).sort((a,b)=>a-b);
          return genIds.map((genId, i) => {
            const genSpans = byGen.get(genId) || [];
            const gen = gens.find(g => (g.generation || g.index || 1) === genId) || gens[i] || {};
            return `<div class="gen"><div class="gen-title"><span class="badge blue">generation ${esc(genId)}</span>${gen.durationMs != null ? `<span>${ms(gen.durationMs)}</span>` : ''}<span>${genSpans.length} span(s)</span></div>${spanBars(trace, genSpans)}</div>`;
          }).join('');
        }
        function renderSpanCards(trace) {
          const spans = trace.spans || [];
          if (!spans.length) return '<div class="empty">No spans.</div>';
          return spans.map(s => {
            const state = !s.succeeded ? 'bad' : s.committed ? 'ok' : 'muted';
            const writes = (s.writes || []).map(w => `<span class="chip">${esc(w)}</span>`).join('');
            const reads = (s.reads || []).map(r => `<span class="chip">${esc(r.id || r)}</span>`).join('');
            return `<div class="span-card">
              <div class="span-head"><span class="span-node">${esc(s.node)}</span><span class="badge ${state === 'bad' ? 'bad' : state === 'ok' ? 'ok' : 'muted'}">${s.succeeded ? (s.committed ? 'committed' : 'no-op') : 'failed'}</span><span class="span-meta">gen ${esc(s.generation)} · ${ms(s.durationMs)} · ${esc(s.outputKind || '')}</span>${s.stage ? `<span class="badge muted">${esc(s.stage)}</span>` : ''}${s.priority ? `<span class="badge muted">p${esc(s.priority)}</span>` : ''}</div>
              ${s.error ? `<div class="row-sub" style="color:var(--red);margin-top:6px">${esc(s.error)}</div>` : ''}
              ${s.trigger ? `<div class="row-sub">trigger: ${esc(s.trigger.type || s.trigger.eventType || '')} · ${esc(s.trigger.artifactId || '')}</div>` : ''}
              <div class="kv">${reads ? `<span class="muted" style="font-size:11px">reads</span>${reads}` : ''}${writes ? `<span class="muted" style="font-size:11px">writes</span>${writes}` : ''}</div>
            </div>`;
          }).join('');
        }
        function renderTools(trace) {
          const calls = trace.toolCalls || [];
          if (!calls.length) return '<div class="empty">No tool calls recorded.</div>';
          return calls.map(c => `<div class="tool-row">
            <div class="seq">#${esc(c.sequence)}</div>
            <div class="row-main"><div class="row-title">${esc(c.name)} ${c.group ? `<span class="badge muted">${esc(c.group)}</span>` : ''}${c.destructive ? `<span class="badge warn">destructive</span>` : ''}${c.requiresApproval ? `<span class="badge blue">approval</span>` : ''}<span class="badge ${c.succeeded ? 'ok' : 'bad'}">${c.succeeded ? 'ok' : 'failed'}</span></div>${c.error ? `<div class="row-sub" style="color:var(--red)">${esc(c.error)}</div>` : ''}</div>
            <div class="row-right">${ms(c.durationMs)}</div></div>`).join('');
        }
        function renderLlm(trace) {
          const calls = trace.llmCalls || [];
          if (!calls.length) return '<div class="empty">No LLM calls recorded.</div>';
          return calls.map(c => `<div class="llm-row">
            <div class="seq">#${esc(c.sequence)}</div>
            <div class="row-main"><div class="row-title">${esc(c.model || 'unknown model')} <span class="badge ${c.succeeded ? 'ok' : 'bad'}">${c.succeeded ? 'ok' : 'failed'}</span></div>
              <div class="row-sub">tokens: ${tokens(c.promptTokens)} → ${tokens(c.completionTokens)}${c.error ? ` · <span style="color:var(--red)">${esc(c.error)}</span>` : ''}</div></div>
            <div class="row-right">${ms(c.durationMs)}</div></div>`).join('');
        }
        function renderDetail() {
          if (mainTab === 'contracts') { renderContracts(); return; }
          const trace = traces.find(t => t.id === selectedId) || filteredTraces()[0];
          if (!trace) { selectedId = null; detailEl.innerHTML = '<div class="empty">No traces yet. Run a flow with Traces = true.</div>'; return; }
          selectedId = trace.id;
          const tokensInfo = traceTokens(trace);
          const spans = trace.spans || [];
          const tools = trace.toolCalls || [];
          const llms = trace.llmCalls || [];
          const content = detailTab === 'spans' ? renderSpanCards(trace)
            : detailTab === 'tools' ? renderTools(trace)
            : detailTab === 'llm' ? renderLlm(trace)
            : detailTab === 'raw' ? `<pre>${esc(JSON.stringify(trace, null, 2))}</pre>`
            : `<div class="panel"><div class="panel-head"><span class="dot"></span>Execution timeline</div><div class="panel-body">${renderOverview(trace)}</div></div>
               <div class="panel"><div class="panel-head"><span class="dot"></span>Spans</div><div class="panel-body">${renderSpanCards(trace)}</div></div>`;
          detailEl.innerHTML = `
            <div class="hero">
              <div><h1>${esc(trace.flow || 'flow')}</h1>
                <div class="hero-sub"><span class="badge ${outcomeClass(trace.outcome)}">${esc(trace.outcome)}</span><span>${esc(time(trace.startedAt))}</span><span class="hash" id="copy-hash" title="Copy hash">${esc((trace.hash || '').slice(0, 16))}…</span></div></div>
              <div><a class="btn" href="${base}/traces" target="_blank" rel="noreferrer">JSON</a></div>
            </div>
            <div class="stats">
              <div class="stat"><div class="k">duration</div><div class="v">${ms(trace.durationMs)}</div><div class="sub">${trace.iterations} generation(s)</div></div>
              <div class="stat"><div class="k">runs</div><div class="v">${trace.runs}</div><div class="sub">${spans.length} node span(s)</div></div>
              <div class="stat"><div class="k">errors</div><div class="v" style="color:${trace.errors ? 'var(--red)' : 'var(--mint)'}">${trace.errors || 0}</div><div class="sub">${spans.filter(s => s.isolated).length} isolated</div></div>
              <div class="stat"><div class="k">tools</div><div class="v">${tools.length}</div><div class="sub">${tools.filter(t => t.destructive).length} destructive</div></div>
              <div class="stat"><div class="k">llm calls</div><div class="v">${llms.length}</div><div class="sub">${tokensInfo ? `${tokens(tokensInfo.total)} tokens` : 'no usage'}</div></div>
            </div>
            <div class="panel">
              <div class="subtabs">
                ${['overview','spans','tools','llm','raw'].map(tab => `<button class="subtab ${detailTab === tab ? 'active' : ''}" data-detail="${tab}">${tab === 'llm' ? 'LLM calls' : tab[0].toUpperCase() + tab.slice(1)}</button>`).join('')}
              </div>
              <div class="panel-body">${content}</div>
            </div>`;
          detailEl.querySelectorAll('[data-detail]').forEach(b => b.onclick = () => { detailTab = b.dataset.detail; renderDetail(); });
          const hash = document.getElementById('copy-hash');
          if (hash) hash.onclick = () => { navigator.clipboard && navigator.clipboard.writeText(trace.hash || ''); hash.textContent = 'copied'; setTimeout(() => hash.textContent = (trace.hash || '').slice(0, 16) + '…', 900); };
        }
        async function renderContracts() {
          if (!contracts) {
            try { contracts = await (await fetch(base + '/contracts')).json(); }
            catch (e) { detailEl.innerHTML = `<div class="empty">Contracts unavailable: ${esc(e)}</div>`; return; }
          }
          const mermaidPromise = contracts.mermaid || fetch(base + '/contracts/mermaid').then(r => r.text()).then(text => { contracts.mermaid = text; return text; }).catch(() => '');
          const mermaid = contracts.mermaid || await mermaidPromise;
          const nodes = contracts.nodes || [];
          const edges = contracts.edges || [];
          detailEl.innerHTML = `
            <div class="hero"><div><h1>${esc(contracts.flow || 'flow')} contract</h1><div class="hero-sub"><span>${nodes.length} nodes</span><span>${edges.length} edges</span><span>${(contracts.inputs || []).length} input(s)</span><span>${(contracts.outputs || []).length} output(s)</span></div></div></div>
            <div class="contracts-grid">
              <div class="panel"><div class="panel-head"><span class="dot"></span>Wiring JSON</div><div class="panel-body"><pre>${esc(JSON.stringify(contracts, null, 2))}</pre></div></div>
              <div class="panel"><div class="panel-head"><span class="dot"></span>Mermaid</div><div class="panel-body"><pre>${esc(mermaid)}</pre></div></div>
            </div>`;
        }
        async function loadTraces() {
          statusEl.textContent = 'loading…';
          try {
            const res = await fetch(base + '/traces');
            if (!res.ok) throw new Error('HTTP ' + res.status);
            traces = await res.json();
            if (!selectedId && traces.length) selectedId = traces[traces.length - 1].id;
            renderList();
            if (mainTab === 'traces') renderDetail();
            statusEl.textContent = traces.length + ' trace(s)';
          } catch (e) {
            statusEl.textContent = 'error: ' + e.message;
          }
        }
        document.getElementById('tab-traces').onclick = () => { mainTab = 'traces'; document.getElementById('tab-traces').classList.add('active'); document.getElementById('tab-contracts').classList.remove('active'); sidebar.style.display = ''; loadTraces(); };
        document.getElementById('tab-contracts').onclick = () => { mainTab = 'contracts'; document.getElementById('tab-contracts').classList.add('active'); document.getElementById('tab-traces').classList.remove('active'); sidebar.style.display = 'none'; renderContracts(); };
        document.getElementById('refresh').onclick = () => mainTab === 'traces' ? loadTraces() : (contracts = null, renderContracts());
        const autoBtn = document.getElementById('auto');
        autoBtn.onclick = () => { autoRefresh = !autoRefresh; autoBtn.classList.toggle('active', autoRefresh); };
        filterEl.addEventListener('input', () => { renderList(); });
        setInterval(() => { if (autoRefresh && mainTab === 'traces') loadTraces(); }, 4000);
        loadTraces();
        </script>
        </body>
        </html>
        """;
}
