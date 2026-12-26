using System.Globalization;
using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Answer steps: compose the cited answer and mark the research turn answered.</summary>
internal static class KnowledgeAnswerSteps
{
    [Node]
    public static async Task<Linked<Answer>?> Build(
        ResearchTurn turn,
        [FromInput("evidences")] IReadOnlyList<Artifact<Evidence>> evidenceArtifacts,
        [FromInput("claims")] IReadOnlyList<Artifact<Claim>> claimArtifacts,
        [FromInput("calculations")] IReadOnlyList<Artifact<Calculation>> calculationArtifacts,
        [FromInput("spreadsheets")] IReadOnlyList<Artifact<Spreadsheet>> spreadsheetArtifacts,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        var queryId = turn.QueryId;
        if (context.Get<Answer>($"answer:{queryId}") is not null)
        {
            return null;
        }
        var evidences = evidenceArtifacts.Select(item => item.Data).ToArray();
        var claims = claimArtifacts.Select(item => item.Data).ToArray();
        var calculations = calculationArtifacts.Select(item => item.Data).ToArray();
        var spreadsheets = spreadsheetArtifacts.Select(item => item.Data).ToArray();
        if (evidences.Length == 0 && calculations.Length == 0)
        {
            return null;
        }
        progress.Report(
            $"Assembling the answer from {evidences.Length} facts and {calculations.Length} calculation(s)...",
            ProgressKind.Agent, new Dictionary<string, object?> { ["count"] = evidences.Length + calculations.Length });
        var sourceByEvidence = evidenceArtifacts.ToDictionary(
            item => item.Id,
            item => item.Data.Source,
            StringComparer.Ordinal);
        var materials = new List<(string Meta, string Text)>();
        if (claimArtifacts.Count > 0)
        {
            foreach (var claim in claimArtifacts.OrderByDescending(item => item.Data.Confidence))
            {
                var linked = context.Related(claim.Id, Relations.DerivedFrom).FirstOrDefault();
                var source = linked is not null && sourceByEvidence.TryGetValue(linked.Id, out var value) ? value : "?";
                var status = claim.Data.Conflict ? "conflict" : claim.Data.Status;
                var meta = $"{source} [conf {claim.Data.Confidence.ToString("0.##", CultureInfo.InvariantCulture)}, {status}]";
                materials.Add((meta, claim.Data.Text));
            }
        }
        else
        {
            foreach (var evidence in evidenceArtifacts.OrderByDescending(item => item.Data.Score))
            {
                var meta = $"{evidence.Data.Source} [score {evidence.Data.Score.ToString("0.##", CultureInfo.InvariantCulture)}]";
                materials.Add((meta, evidence.Data.Text));
            }
        }
        foreach (var calculation in calculations)
        {
            materials.Add(("calc",
                $"{calculation.Description} = {calculation.Value.ToString("0.##", CultureInfo.InvariantCulture)}"));
        }
        var conflicts = claims.Count(claim => claim.Conflict);
        var materialLines = string.Join("\n", materials.Select(item => $"- {item.Meta}: {item.Text}"));
        if (conflicts > 0 && claims.Length > 0)
        {
            materialLines += $"\n\n⚠ Contradictions found between claims (n={conflicts}).";
        }
        var sections = new List<string>
        {
            """
            Assemble a coherent answer to the question based on the facts.
            """,
        };
        if (calculations.Length > 0 && resources.Get("skills") is SkillLibrary skills)
        {
            var situation = "reporting an answer backed by a number computed from structured storage (a spreadsheet/CSV table)";
            foreach (var skill in skills.Match(situation))
            {
                sections.Add($"Instruction ({skill.Name}): {skill.Body}");
            }
        }
        var conversation = KnowledgeCommon.ConversationText(context, queryId);
        if (conversation.Length > 0)
        {
            sections.Add(conversation);
        }
        sections.Add($"""
            Question: {turn.Text}
            Facts:
            {materialLines}
            """);
        var prompt = string.Join("\n\n", sections);
        var body = await KnowledgeCompletion.CompleteAsync<AnswerBody>(resources.TryGet<ILLMProvider>(), prompt, cancellationToken)
            .ConfigureAwait(false);
        string text;
        if (body?.Text.Trim() is { Length: > 0 } generated)
        {
            text = generated;
        }
        else
        {
            var parts = materials.Take(KnowledgeCommon.FallbackTopN)
                .Select(item => item.Meta == "calc"
                    ? $"• Calc: {item.Text}"
                    : $"• {item.Meta}: {item.Text}")
                .ToList();
            var calcNote = calculations.Length > 0
                ? "\n\nAlso: " + string.Join("; ", calculations.Select(calculation =>
                    $"{calculation.Description} = {calculation.Value.ToString("0.##", CultureInfo.InvariantCulture)}"))
                : "";
            text = "Failed to assemble a coherent answer. " +
                   "Here are the most relevant documentation fragments and calculations:\n\n" +
                   string.Join("\n\n", parts) + calcNote;
        }
        var sources = evidenceArtifacts.Select(evidence => evidence.Data.Source)
            .Concat(spreadsheetArtifacts.Select(sheet => $"{sheet.Data.SourceId}:{sheet.Data.Path}"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        progress.Report($"Done: {sources.Length} sources", ProgressKind.Agent,
            new Dictionary<string, object?> { ["done"] = true, ["sources"] = sources });
        var links = evidenceArtifacts.Select(evidence => new ProvenanceLink(Relations.SupportedBy, evidence.Id))
            .Concat(calculationArtifacts.Select(calculation => new ProvenanceLink(Relations.SupportedBy, calculation.Id)))
            .ToArray();
        return new Linked<Answer>(new Answer(queryId, text, sources), $"answer:{queryId}", links);
    }

    [Node]
    public static Updated<ResearchTurn>? MarkAnswered(Answer answer, Artifact<ResearchTurn>? turn)
    {
        _ = answer;
        if (turn is null || turn.Data.Status == "answered")
        {
            return null;
        }
        return new Updated<ResearchTurn>(turn.Id, turn.Data with { Status = "answered" });
    }
}
