using System.Net;
using System.Text;
using System.Text.Json;

namespace Reactifact.AspNetCore;

/// <summary>Renders the Python-parity contracts page from an <see cref="Application"/>.</summary>
internal static class ContractsPageHtml
{
    public static string Render(
        Application application,
        string basePath,
        string title = "Reactifact contracts",
        string? templateDirectory = null)
    {
        _ = basePath;
        var wiring = application.Pipeline.Wiring();
        var favicon = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            HtmlTemplates.LoadRaw("favicon.svg", templateDirectory)));
        var summary = BuildSummary(wiring);
        var overview = BuildOverview(wiring);
        var wiringHtml = BuildWiring(wiring);
        var groups = BuildGroups(wiring);
        var sources = new Dictionary<string, string>
        {
            ["flow"] = application.Pipeline.Mermaid(),
            ["artifacts"] = BuildArtifactMermaid(wiring),
        };
        // JsonDefaults uses UnsafeRelaxedJsonEscaping; re-escape characters that
        // could break out of the inline <script> block in the contracts page.
        var sourcesJson = JsonSerializer.Serialize(sources, JsonDefaults.Options)
            .Replace("<", "\\u003C", StringComparison.Ordinal)
            .Replace(">", "\\u003E", StringComparison.Ordinal)
            .Replace("&", "\\u0026", StringComparison.Ordinal)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal);
        return HtmlTemplates.Render("contracts.html", new Dictionary<string, string>
        {
            ["TITLE"] = Escape(title),
            ["FAVICON"] = favicon,
            ["SUMMARY"] = summary,
            ["OVERVIEW"] = overview,
            ["WIRING"] = wiringHtml,
            ["GROUPS"] = groups,
            ["MERMAID_SOURCES"] = sourcesJson,
        }, templateDirectory);
    }

    private static string BuildSummary(WiringReport wiring)
    {
        var stages = wiring.Stages.Count > 0
            ? $"<span><b>{wiring.Stages.Count}</b> stages</span>"
            : "";
        return $"<span><b>{wiring.Nodes.Count}</b> nodes</span>{stages}" +
               $"<span><b>{wiring.Edges.Count}</b> edges</span><span class=\"ok\">validation ok</span>";
    }

    private static string BuildOverview(WiringReport wiring)
    {
        var seeds = wiring.Inputs.Select(input => input.Name ?? input.Type).ToArray();
        var answers = wiring.Outputs.Select(output => output.Type).ToArray();
        var seedHtml = seeds.Length == 0
            ? "<span class=\"muted\">—</span>"
            : "<div class=\"chips\">" + string.Concat(seeds.Select(value =>
                $"<span class=\"chip\">{Escape(value)}</span>")) + "</div>";
        var answerHtml = answers.Length == 0
            ? "<span class=\"muted\">—</span>"
            : "<div class=\"chips\">" + string.Concat(answers.Select(value =>
                $"<span class=\"chip\">{Escape(value)}</span>")) + "</div>";
        var stageChips = wiring.Stages.Count == 0
            ? "<span class=\"muted\">flat (no stages)</span>"
            : string.Join("<span class=\"stage-arrow\">→</span>", wiring.Stages.Select(stage =>
                $"<a class=\"stage-link\" href=\"#stage-{Slug(stage.Name)}\">{Escape(stage.Name)}</a>"));
        return "<section class=\"card overview-card\" id=\"flow-overview\">" +
               "<div class=\"card-head\"><h2>Flow contract</h2>" +
               "<span class=\"hint\">endpoints, stages and validation</span></div>" +
               "<div class=\"overview-grid\">" +
               $"<div class=\"overview-item\"><div class=\"io-label\">seed</div>{seedHtml}</div>" +
               $"<div class=\"overview-item\"><div class=\"io-label\">answer</div>{answerHtml}</div>" +
               "<div class=\"overview-item overview-stages\"><div class=\"io-label\">stages</div>" +
               $"<div class=\"stage-sequence\">{stageChips}</div></div>" +
               "<div class=\"overview-item\"><div class=\"io-label\">contract</div>" +
               $"<div class=\"overview-facts\"><b>{wiring.Nodes.Count}</b> nodes · " +
               $"<b>{wiring.Edges.Count}</b> edges</div></div>" +
               "</div><div class=\"validation-ok\" id=\"validation-banner\">" +
               "Validation ok · 0 errors · 0 warnings</div></section>";
    }

    private static string BuildWiring(WiringReport wiring)
    {
        var builder = new StringBuilder();
        builder.Append("<div class=\"wiring-view\">");
        builder.Append("<h3>Nodes</h3><div class=\"wiring-scroll\"><table class=\"wiring-table\"><thead><tr>")
            .Append("<th>node</th><th>produces</th><th>stage</th><th>inputs</th><th>priority</th>")
            .Append("</tr></thead><tbody>");
        foreach (var node in wiring.Nodes)
        {
            var inputs = string.Join(", ", node.Inputs.Select(binding =>
                $"{binding.Name}: {binding.Type} ({UiTraceProjection.Snake(binding.Event.ToString())})"));
            var search = Escape($"{node.Name} {node.Produces} {node.Stage} {inputs}");
            builder.Append($"<tr data-search=\"{search}\"><td><a href=\"#group-{Slug(node.Name)}\"><code>{Escape(node.Name)}</code></a></td>")
                .Append($"<td><code>{Escape(node.Produces)}</code></td>")
                .Append($"<td>{Escape(node.Stage ?? "—")}</td>")
                .Append($"<td>{Escape(inputs)}</td>")
                .Append($"<td>{node.Priority}</td></tr>");
        }
        builder.Append("</tbody></table></div>");
        builder.Append("<h3>Wiring edges</h3><div class=\"wiring-scroll\"><table class=\"wiring-table\"><thead><tr>")
            .Append("<th>from</th><th>type</th><th>binding</th><th>event</th><th>to</th>")
            .Append("</tr></thead><tbody>");
        foreach (var edge in wiring.Edges)
        {
            var from = edge.FromNode ?? "flow.input";
            var search = Escape($"{from} {edge.Type} {edge.ToNode} {edge.Binding} {edge.Event}");
            builder.Append($"<tr data-search=\"{search}\"><td><code>{Escape(from)}</code></td>")
                .Append($"<td><code>{Escape(edge.Type)}</code></td>")
                .Append($"<td>{Escape(edge.Binding)}</td>")
                .Append($"<td>{Escape(UiTraceProjection.Snake(edge.Event.ToString()))}</td>")
                .Append($"<td><a href=\"#group-{Slug(edge.ToNode)}\"><code>{Escape(edge.ToNode)}</code></a></td></tr>");
        }
        builder.Append("</tbody></table></div></div>");
        return builder.ToString();
    }

    private static string BuildGroups(WiringReport wiring)
    {
        if (wiring.Stages.Count == 0)
        {
            return string.Concat(wiring.Nodes.Select(NodeGroup));
        }
        var byName = wiring.Nodes.ToDictionary(node => node.Name, StringComparer.Ordinal);
        var builder = new StringBuilder();
        foreach (var stage in wiring.Stages)
        {
            var members = stage.Nodes.Where(byName.ContainsKey).Select(name => byName[name]).ToArray();
            var search = Escape(string.Join(' ', new[] { stage.Name, "stage", stage.Wake.ToString(),
                stage.Reopen ? "reopen" : "" }.Concat(members.Select(node => node.Name))));
            builder.Append($"<details class=\"tree-stage\" id=\"stage-{Slug(stage.Name)}\" open data-search=\"{search}\">")
                .Append("<summary class=\"stage-row\">")
                .Append($"<span class=\"stage-name\">{Escape(stage.Name)}</span>")
                .Append($"<a class=\"anchor\" href=\"#stage-{Slug(stage.Name)}\" onclick=\"event.stopPropagation()\" title=\"link to stage\">#</a>")
                .Append("<span class=\"badge stage\">stage</span>")
                .Append($"<span class=\"pill\">wake {Escape(UiTraceProjection.Snake(stage.Wake.ToString()))}</span>")
                .Append(stage.Reopen ? "<span class=\"pill reopen\">reopen</span>" : "")
                .Append("<span class=\"spacer\"></span>")
                .Append($"<span class=\"count\">{members.Length} node(s)</span></summary>")
                .Append("<div class=\"tree-stage-children\">")
                .Append(string.Concat(members.Select(NodeGroup)))
                .Append("</div></details>");
        }
        return builder.ToString();
    }

    private static string NodeGroup(NodeWiring node)
    {
        var id = "group-" + Slug(node.Name);
        var search = Escape(string.Join(' ', new[] { node.Name, node.Produces, node.Stage ?? "" }
            .Concat(node.Inputs.Select(binding => $"{binding.Name} {binding.Type} {binding.Event}"))));
        var signature = $"{node.Name}: {string.Join(", ", node.Inputs.Select(binding => binding.Type))} -> {node.Produces}";
        var inputs = string.Concat(node.Inputs.Select(binding =>
            $"<span class=\"chip\">{Escape(binding.Name)}: {Escape(binding.Type)} · {Escape(UiTraceProjection.Snake(binding.Event.ToString()))}</span>"));
        var flags = new List<string>();
        foreach (var binding in node.Inputs)
        {
            if (!binding.Trigger) flags.Add("readonly");
            if (binding.Optional) flags.Add("optional");
            if (binding.Many) flags.Add("many");
            if (binding.Debounced) flags.Add("debounced");
            if (binding.Unscoped) flags.Add("unscoped");
            if (binding.JoinGroup is not null) flags.Add("join:" + binding.JoinGroup);
            if (binding.AnyOfTypes.Count > 0) flags.Add("anyOf:" + string.Join("|", binding.AnyOfTypes));
        }
        var meta = $"<span class=\"pill\">priority {node.Priority}</span>" +
                   (flags.Count > 0 ? $"<span class=\"pill\">{Escape(string.Join(", ", flags))}</span>" : "") +
                   (node.Provenance is not null ? $"<span class=\"pill\">provenance {Escape(node.Provenance)}</span>" : "");
        var stage = node.Stage is null ? "" : $"<span class=\"badge stage\">stage {Escape(node.Stage)}</span>";
        return $"<details class=\"group tree-group tree-node contract-node\" id=\"{id}\" open data-search=\"{search}\">" +
               "<summary class=\"tree-row group-row\">" +
               $"<span class=\"tree-name\"><code>{Escape(node.Name)}</code></span>" +
               $"<a class=\"anchor\" href=\"#{id}\" onclick=\"event.stopPropagation()\" title=\"link to node\">#</a>" +
               $"{stage}<span class=\"badge accent\">node</span><span class=\"spacer\"></span>" +
               $"<span class=\"count\">{node.Inputs.Count} input(s)</span></summary>" +
               "<div class=\"tree-children node-body tree-step\">" +
               $"<div class=\"node-sig\"><code>{Escape(signature)}</code></div>" +
               $"<div class=\"tree-meta\">{meta}</div>" +
               "<div class=\"tree-io\">" +
               $"<div><div class=\"io-label\">inputs</div><div class=\"chips\">{inputs}</div></div>" +
               $"<div><div class=\"io-label\">outputs</div><div class=\"chips\"><span class=\"chip\">{Escape(node.Produces)}</span></div></div>" +
               "</div></div></details>";
    }

    private static string BuildArtifactMermaid(WiringReport wiring)
    {
        static string Id(string prefix, string value) =>
            prefix + "_" + new string(value.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var builder = new StringBuilder("flowchart LR\n");
        foreach (var input in wiring.Inputs)
        {
            builder.Append("  ").Append(Id("in", input.Type)).Append("([\"").Append(EscapeMermaid(input.Name ?? input.Type)).AppendLine("\"])");
        }
        foreach (var type in wiring.Nodes.Select(node => node.Produces).Distinct(StringComparer.Ordinal))
        {
            builder.Append("  ").Append(Id("art", type)).Append("[\"").Append(EscapeMermaid(type)).AppendLine("\"]");
        }
        foreach (var edge in wiring.Edges)
        {
            var from = edge.FromNode is null
                ? Id("in", edge.Type)
                : Id("art", wiring.Nodes.FirstOrDefault(node => node.Name == edge.FromNode)?.Produces ?? edge.Type);
            var to = Id("art", wiring.Nodes.FirstOrDefault(node => node.Name == edge.ToNode)?.Produces ?? edge.Type);
            builder.Append("  ").Append(from).Append(" --> ").AppendLine(to);
        }
        foreach (var output in wiring.Outputs)
        {
            builder.Append("  ").Append(Id("art", output.Type)).Append(" --> ")
                .Append(Id("out", output.Type)).Append("([\"").Append(EscapeMermaid(output.Type)).AppendLine("\"])");
        }
        return builder.ToString();
    }

    private static string EscapeMermaid(string value) =>
        value.Replace("\"", "'", StringComparison.Ordinal);

    private static string Escape(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static string Slug(string value)
    {
        var builder = new StringBuilder();
        foreach (var c in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }
        return builder.ToString().Trim('-');
    }
}
