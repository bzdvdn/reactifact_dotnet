using System.Globalization;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Typed multi-source knowledge flow: plan → search → evidence/claims + calculation → answer.</summary>
public static class KnowledgeFlow
{
    static KnowledgeFlow()
    {
        ArtifactTypes.Register<UserQuery>();
        ArtifactTypes.Register<ChatReply>();
        ArtifactTypes.Register<ResearchTurn>();
        ArtifactTypes.Register<SearchDone>();
        ArtifactTypes.Register<SourceRef>();
        ArtifactTypes.Register<TypedDoc>();
        ArtifactTypes.Register<Spreadsheet>();
        ArtifactTypes.Register<Evidence>();
        ArtifactTypes.Register<Claim>();
        ArtifactTypes.Register<Calculation>();
        ArtifactTypes.Register<Answer>();
    }

    /// <summary>Builds the knowledge flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("knowledge");
        var query = flow.Input<UserQuery>("query");
        var queryScope = Scope.ByField("QueryId").WithOwner<UserQuery>();

        var planner = flow.Node<IKnowledgeRouteResult>("planner", PlanStep, Inputs.Of(("query", query)));
        var replyPort = planner.Created.Case<ChatReply>();
        var researchPort = planner.Created.Case<ResearchTurn>();
        flow.Output(replyPort);

        var claimsWatch = flow.Watch<Claim>("claims");
        var searches = flow.Watch<SearchDone>("search_done");
        var searchDone = flow.Node<SearchDone>("search_scout", SearchStep,
            Inputs.Of(
                ("turn", researchPort),
                ("searches", searches.Many().Readonly().Optional())),
            scope: queryScope);

        var allRefs = flow.Watch<SourceRef>("source_refs");
        var textRefs = allRefs.Where(reference => !KnowledgeCommon.IsStructured(reference));
        var tableRefs = allRefs.Where(reference => KnowledgeCommon.IsStructured(reference));

        var textDocs = flow.Node<TypedDoc>("resolver", ResolveTextStep,
            Inputs.Of(("ref", textRefs)), provenance: null);
        var spreadsheets = flow.Node<Spreadsheet>("table_resolver", ResolveTableStep,
            Inputs.Of(("ref", tableRefs)), provenance: null);
        var evidences = flow.Node<Evidence>("evidence_builder", ExtractEvidenceStep,
            Inputs.Of(("doc", textDocs)), provenance: null);
        var verifier = flow.Node<Claim>("verifier", VerifyClaimsStep,
            Inputs.Of(
                ("evidence", evidences),
                ("claims", claimsWatch.Many().Readonly().Optional())),
            provenance: null,
            scope: queryScope);
        var calculations = flow.Node<Calculation>("calculator", CalculateStep,
            Inputs.Of(
                ("sheet", spreadsheets),
                ("turn", researchPort.Readonly())),
            provenance: null,
            scope: queryScope);

        var readiness = flow.AnyOf(
            searchDone.Created,
            textDocs.Created,
            spreadsheets.Created,
            evidences.Created,
            claimsWatch,
            calculations.Created);
        flow.Node<ResearchTurn>("progress_evaluator", EvaluateTurnStep,
            Inputs.Of(
                ("ready", readiness),
                ("turn", researchPort.Readonly().Optional()),
                ("refs", allRefs.Many().Readonly().Optional()),
                ("docs", textDocs.Created.Many().Readonly().Optional()),
                ("sheets", spreadsheets.Created.Many().Readonly().Optional()),
                ("evidences", evidences.Created.Many().Readonly().Optional()),
                ("claims", claimsWatch.Many().Readonly().Optional()),
                ("calculations", calculations.Created.Many().Readonly().Optional()),
                ("searches", searches.Many().Readonly().Optional())),
            provenance: null,
            priority: 100,
            scope: queryScope);

        var answerable = flow.Watch<ResearchTurn>("answerable_turns")
            .Where(turn => turn.Status == "answerable");
        var answer = flow.Node<Answer>("answer_builder", BuildAnswerStep,
            Inputs.Of(
                ("turn", answerable),
                ("evidences", evidences.Created.Many().Readonly().Optional()),
                ("claims", claimsWatch.Many().Readonly().Optional()),
                ("calculations", calculations.Created.Many().Readonly().Optional()),
                ("spreadsheets", spreadsheets.Created.Many().Readonly().Optional())),
            provenance: null,
            scope: queryScope);
        flow.Node<ResearchTurn>("answer_marker", MarkAnsweredStep,
            Inputs.Of(
                ("answer", answer.Created),
                ("turn", researchPort.Readonly().Optional())),
            provenance: null,
            priority: 10,
            scope: queryScope);
        flow.Output(answer);
        return flow;
    }

    [Node]
    private static async Task<IKnowledgeRouteResult> PlanStep(
        Artifact<UserQuery> query,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var text = query.Data.Text.Trim();
        if (KnowledgeCommon.RequiresResearch(text))
        {
            progress.Report("Question requires a documentation search", ProgressKind.Agent);
            return new ResearchTurn(query.Id, text, "researching");
        }
        if (KnowledgeCommon.IsGreeting(text))
        {
            progress.Report("Replying to the greeting", ProgressKind.Agent);
            return new ChatReply(query.Id, KnowledgeCommon.GreetingText, "greeting");
        }
        progress.Report("Replying from general knowledge", ProgressKind.Agent);
        var provider = resources.TryGet<ILLMProvider>();
        var body = await CompleteAsync<AnswerBody>(provider,
            $"Answer concisely and to the point:\n{text}", cancellationToken).ConfigureAwait(false);
        var reply = body?.Text.Trim() is { Length: > 0 } value
            ? value
            : "This question doesn't require consulting the documentation.";
        return new ChatReply(query.Id, reply, "direct");
    }

    [Node]
    private static async Task<SearchDone?> SearchStep(
        ResearchTurn turn,
        IReadOnlyList<Artifact<SearchDone>> searches,
        Changes changes,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        if (searches.Count > 0)
        {
            return null;
        }
        var references = await SourceSearch.SearchAsync(
            resources,
            turn.Text,
            turn.QueryId,
            limit: KnowledgeCommon.ScoutLimit,
            onStart: sourceId => progress.Report($"Searching for information in source «{sourceId}»...",
                ProgressKind.Agent, new Dictionary<string, object?> { ["source"] = sourceId }),
            onCount: (sourceId, count) => progress.Report($"Found {count} matches in «{sourceId}»",
                ProgressKind.Agent, new Dictionary<string, object?> { ["source"] = sourceId, ["count"] = count }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var reference in references)
        {
            changes.Create(reference, SourceSearch.SourceRefId(reference, turn.QueryId));
        }
        return new SearchDone(turn.QueryId);
    }

    [Node]
    private static async Task<Linked<TypedDoc>?> ResolveTextStep(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("resolver requires a trigger");
        }
        var refArtifact = context.Get<SourceRef>(trigger.ArtifactId);
        if (refArtifact is null)
        {
            return null;
        }
        var reference = refArtifact.Data;
        var source = resources.GetSource(reference.SourceId);
        if (source is null)
        {
            return null;
        }
        progress.Report($"Reading document «{reference.Locator}» from {reference.SourceId}...",
            ProgressKind.Agent, new Dictionary<string, object?>
            {
                ["source"] = reference.SourceId,
                ["path"] = reference.Locator,
            });
        object? content;
        try
        {
            content = await source.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
        var doc = new TypedDoc(reference.SourceId, reference.Locator, content?.ToString() ?? "",
            reference.QueryId, reference.Score ?? 0.0);
        return new Linked<TypedDoc>(
            doc,
            $"resolved:{refArtifact.Id}",
            new ProvenanceLink(Relations.ResolvedFrom, refArtifact.Id));
    }

    [Node]
    private static async Task<Linked<Spreadsheet>?> ResolveTableStep(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("table resolver requires a trigger");
        }
        var refArtifact = context.Get<SourceRef>(trigger.ArtifactId);
        if (refArtifact is null)
        {
            return null;
        }
        var reference = refArtifact.Data;
        var source = resources.GetSource(reference.SourceId);
        if (source is null)
        {
            return null;
        }
        progress.Report($"Reading spreadsheet «{reference.Locator}» from {reference.SourceId}...",
            ProgressKind.Agent, new Dictionary<string, object?>
            {
                ["source"] = reference.SourceId,
                ["path"] = reference.Locator,
            });
        object? payload;
        try
        {
            payload = await source.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
        var table = payload as SourceTable;
        var sheet = new Spreadsheet(
            reference.SourceId,
            reference.Locator,
            table?.Columns ?? [],
            table?.Rows ?? [],
            reference.QueryId);
        return new Linked<Spreadsheet>(
            sheet,
            $"sheet:{reference.StableId()}",
            new ProvenanceLink(Relations.MaterializedFrom, refArtifact.Id));
    }

    [Node]
    private static async Task<Linked<Evidence>> ExtractEvidenceStep(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("evidence builder requires a trigger");
        }
        var docArtifact = context.Get<TypedDoc>(trigger.ArtifactId)
                          ?? throw new InvalidOperationException("evidence builder trigger is not a TypedDoc");
        var doc = docArtifact.Data;
        progress.Report($"Extracting key facts from «{doc.Path}»...", ProgressKind.Agent,
            new Dictionary<string, object?> { ["path"] = doc.Path });
        var body = await CompleteAsync<AnswerBody>(resources.TryGet<ILLMProvider>(),
            $"Extract a short factual digest from the document:\n{doc.Content}", cancellationToken).ConfigureAwait(false);
        var text = body?.Text.Trim() is { Length: > 0 } value
            ? value
            : KnowledgeCommon.TruncateAtWord(string.Join(" ", doc.Content.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)), 200);
        var evidence = new Evidence(doc.QueryId, text, $"{doc.SourceId}:{doc.Path}", doc.Score);
        return new Linked<Evidence>(
            evidence,
            $"evidence:{doc.QueryId}:{doc.Path}:{docArtifact.Id}",
            new ProvenanceLink(Relations.ExtractedFrom, docArtifact.Id));
    }

    [Node]
    private static Task<Claim?> VerifyClaimsStep(
        ArtifactEvent? trigger,
        Changes changes,
        IReadOnlyList<Artifact<Claim>> claims,
        IReadOnlyContext context,
        Progress progress)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("verifier requires a trigger");
        }
        var evidenceArtifact = context.Get<Evidence>(trigger.ArtifactId)
                               ?? throw new InvalidOperationException("verifier trigger is not an Evidence");
        var evidence = evidenceArtifact.Data;
        var doc = KnowledgeCommon.SourceDocOf(context, evidenceArtifact);
        var docText = doc?.Content ?? "";
        progress.Report($"Verifying facts from «{evidence.Source}»...", ProgressKind.Agent,
            new Dictionary<string, object?> { ["source"] = evidence.Source });
        var newItems = KnowledgeCommon.SplitSentences(evidence.Text)
            .Select((sentence, index) => (Id: $"claim:{evidenceArtifact.Id}:{index}", Text: sentence))
            .ToArray();
        if (newItems.Length == 0)
        {
            return Task.FromResult<Claim?>(null);
        }
        var existingClaims = claims.Where(artifact => artifact.Data.QueryId == evidence.QueryId).ToArray();
        var conflicting = new HashSet<string>(StringComparer.Ordinal);
        var existingConflicting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, text) in newItems)
        {
            foreach (var (otherId, otherText) in newItems)
            {
                if (string.CompareOrdinal(id, otherId) >= 0)
                {
                    continue;
                }
                if (KnowledgeCommon.Similarity(text, otherText) >= 0.5 &&
                    KnowledgeCommon.HasNegation(text) != KnowledgeCommon.HasNegation(otherText))
                {
                    conflicting.Add(id);
                    conflicting.Add(otherId);
                }
            }
            foreach (var other in existingClaims)
            {
                if (KnowledgeCommon.Similarity(text, other.Data.Text) >= 0.5 &&
                    KnowledgeCommon.HasNegation(text) != KnowledgeCommon.HasNegation(other.Data.Text))
                {
                    conflicting.Add(id);
                    existingConflicting.Add(other.Id);
                }
            }
        }
        foreach (var (id, sentence) in newItems)
        {
            if (context.Get<Claim>(id) is not null)
            {
                continue;
            }
            var support = KnowledgeCommon.TokenSupport(sentence, docText);
            var confidence = Math.Round(Math.Min(1.0, (0.3 + 0.7 * support) * 0.6 + 0.4 * (evidence.Score > 0 ? evidence.Score : 0.3)), 2);
            var status = support >= 0.6 ? "verified" : support >= 0.35 ? "weak" : "unverified";
            var claim = new Claim(evidence.QueryId, sentence, confidence, status, conflicting.Contains(id));
            changes.Create(claim, id);
            changes.Link(id, Relations.DerivedFrom, evidenceArtifact.Id);
            foreach (var (otherId, otherText) in newItems)
            {
                if (id != otherId &&
                    KnowledgeCommon.Similarity(sentence, otherText) >= 0.5 &&
                    KnowledgeCommon.HasNegation(sentence) != KnowledgeCommon.HasNegation(otherText))
                {
                    changes.Link(id, Relations.ContradictedBy, otherId);
                }
            }
        }
        foreach (var other in existingClaims)
        {
            if (existingConflicting.Contains(other.Id) && !other.Data.Conflict)
            {
                changes.Update(other.Id, other.Data with { Conflict = true });
            }
        }
        return Task.FromResult<Claim?>(null);
    }

    [Node]
    private static Task<Linked<Calculation>?> CalculateStep(
        [FromInput("sheet")] Artifact<Spreadsheet> sheetArtifact,
        ResearchTurn turn,
        Progress progress)
    {
        var sheet = sheetArtifact.Data;
        var function = KnowledgeCommon.AggregateIntent(turn.Text);
        if (function is null)
        {
            return Task.FromResult<Linked<Calculation>?>(null);
        }
        var (column, values) = KnowledgeCommon.NumericColumn(sheet);
        if (column is null || values.Count == 0)
        {
            return Task.FromResult<Linked<Calculation>?>(null);
        }
        var value = function switch
        {
            "sum" => values.Sum(),
            "mean" => values.Average(),
            "max" => values.Max(),
            _ => values.Min(),
        };
        value = Math.Round(value, 2);
        var label = function switch
        {
            "sum" => "Sum",
            "mean" => "Mean",
            "max" => "Maximum",
            _ => "Minimum",
        };
        var description = $"{label} over column «{column}» ({values.Count} rows, {sheet.SourceId}:{sheet.Path})";
        progress.Report($"Computing: {description} = {value.ToString("0.##", CultureInfo.InvariantCulture)}",
            ProgressKind.Agent, new Dictionary<string, object?> { ["path"] = sheet.Path });
        var calculation = new Calculation(sheet.QueryId, description, value, column, values.Count);
        return Task.FromResult<Linked<Calculation>?>(
            new Linked<Calculation>(
                calculation,
                $"calc:{sheet.QueryId}:{sheetArtifact.Id}",
                new ProvenanceLink(Relations.DerivedFrom, sheetArtifact.Id)));
    }

    [Node]
    private static Task<ResearchTurn?> EvaluateTurnStep(
        [FromInput("turn")] Artifact<ResearchTurn>? turnArtifact,
        IReadOnlyList<Artifact<SourceRef>> refs,
        IReadOnlyList<Artifact<TypedDoc>> docs,
        IReadOnlyList<Artifact<Spreadsheet>> sheets,
        IReadOnlyList<Artifact<Evidence>> evidences,
        IReadOnlyList<Artifact<Claim>> claims,
        IReadOnlyList<Artifact<Calculation>> calculations,
        IReadOnlyList<Artifact<SearchDone>> searches,
        Changes changes,
        IReadOnlyContext context,
        Progress progress)
    {
        if (turnArtifact is null || turnArtifact.Data.Status is "answered" or "insufficient")
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        var queryId = turnArtifact.Data.QueryId;
        var searchDone = searches.Count > 0;
        if (searchDone && refs.Count == 0)
        {
            progress.Report("Research status: researching → insufficient", ProgressKind.Agent,
                new Dictionary<string, object?> { ["query_id"] = queryId });
            changes.Update(turnArtifact.Id, turnArtifact.Data with { Status = "insufficient" });
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (refs.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        var textRefs = refs.Where(item => !KnowledgeCommon.IsStructured(item.Data)).ToArray();
        var tableRefs = refs.Where(item => KnowledgeCommon.IsStructured(item.Data)).ToArray();

        bool HasDoc(Artifact<SourceRef> reference) => docs.Any(doc =>
            string.Equals(doc.Data.SourceId, reference.Data.SourceId, StringComparison.Ordinal) &&
            string.Equals(doc.Data.Path, reference.Data.Locator, StringComparison.Ordinal));
        bool HasSheet(Artifact<SourceRef> reference) => sheets.Any(sheet =>
            string.Equals(sheet.Data.SourceId, reference.Data.SourceId, StringComparison.Ordinal) &&
            string.Equals(sheet.Data.Path, reference.Data.Locator, StringComparison.Ordinal));
        if (textRefs.Any(reference => !HasDoc(reference)) || tableRefs.Any(reference => !HasSheet(reference)))
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (docs.Count > 0)
        {
            if (evidences.Count < docs.Count || claims.Count == 0)
            {
                return Task.FromResult<ResearchTurn?>(null);
            }
            var claimSources = claims.SelectMany(claim => context.Related(claim.Id, Relations.DerivedFrom)
                    .Select(related => related.Id))
                .ToHashSet(StringComparer.Ordinal);
            if (evidences.Any(evidence => !claimSources.Contains(evidence.Id)))
            {
                return Task.FromResult<ResearchTurn?>(null);
            }
        }
        if (KnowledgeCommon.AggregateIntent(turnArtifact.Data.Text) is not null && sheets.Count > 0 && calculations.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (evidences.Count == 0 && calculations.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        progress.Report("Research status: researching → answerable", ProgressKind.Agent,
            new Dictionary<string, object?> { ["query_id"] = queryId });
        changes.Update(turnArtifact.Id, turnArtifact.Data with { Status = "answerable" });
        return Task.FromResult<ResearchTurn?>(null);
    }

    [Node]
    private static async Task<Linked<Answer>?> BuildAnswerStep(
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
        var prompt = "Assemble a coherent answer to the question based on the facts.";
        if (calculations.Length > 0 && resources.Get("skills") is SkillLibrary skills)
        {
            var situation = "reporting an answer backed by a number computed from structured storage (a spreadsheet/CSV table)";
            foreach (var skill in skills.Match(situation))
            {
                prompt += $"\n\nInstruction ({skill.Name}): {skill.Body}";
            }
        }
        var conversation = KnowledgeCommon.ConversationText(context, queryId);
        if (conversation.Length > 0)
        {
            prompt += $"\n\n{conversation}";
        }
        prompt += $"\nQuestion: {turn.Text}\nFacts:\n{materialLines}";
        var body = await CompleteAsync<AnswerBody>(resources.TryGet<ILLMProvider>(), prompt, cancellationToken)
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
    private static Updated<ResearchTurn>? MarkAnsweredStep(Answer answer, Artifact<ResearchTurn>? turn)
    {
        _ = answer;
        if (turn is null || turn.Data.Status == "answered")
        {
            return null;
        }
        return new Updated<ResearchTurn>(turn.Id, turn.Data with { Status = "answered" });
    }

    private static async ValueTask<T?> CompleteAsync<T>(
        ILLMProvider? provider,
        string user,
        CancellationToken cancellationToken) where T : class
    {
        if (provider is null)
        {
            return null;
        }
        try
        {
            var request = new LLMRequest
            {
                Messages = [LLMMessage.User(user)],
                MaxOutputTokens = 512,
            };
            return await StructuredLLM.CompleteAsync<T>(provider, request, maxAttempts: 2,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
        {
            return null;
        }
    }
}
