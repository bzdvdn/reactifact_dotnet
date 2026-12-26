namespace Reactifact.KnowledgeExample;

/// <summary>
/// Assembly of the typed multi-source knowledge flow:
/// plan → search → evidence/claims + calculation → answer.
/// Node steps live in <c>Steps/</c>; this type only registers artifacts and wires the graph.
/// </summary>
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

        var planner = flow.Node<IKnowledgeRouteResult>("planner", KnowledgePlanStep.Run,
            Inputs.Of(("query", query)));
        var replyPort = planner.Created.Case<ChatReply>();
        var researchPort = planner.Created.Case<ResearchTurn>();
        flow.Output(replyPort);

        var claimsWatch = flow.Watch<Claim>("claims");
        var searches = flow.Watch<SearchDone>("search_done");
        var searchDone = flow.Node<SearchDone>("search_scout", KnowledgeSearchStep.Run,
            Inputs.Of(
                ("turn", researchPort),
                ("searches", searches.Many().Readonly().Optional())),
            scope: queryScope);

        var allRefs = flow.Watch<SourceRef>("source_refs");
        var textRefs = allRefs.Where(reference => !KnowledgeCommon.IsStructured(reference));
        var tableRefs = allRefs.Where(reference => KnowledgeCommon.IsStructured(reference));

        var textDocs = flow.Node<TypedDoc>("resolver", KnowledgeResolveSteps.ResolveText,
            Inputs.Of(("ref", textRefs)), provenance: null);
        var spreadsheets = flow.Node<Spreadsheet>("table_resolver", KnowledgeResolveSteps.ResolveTable,
            Inputs.Of(("ref", tableRefs)), provenance: null);
        var evidences = flow.Node<Evidence>("evidence_builder", KnowledgeEvidenceStep.Extract,
            Inputs.Of(("doc", textDocs)), provenance: null);
        var verifier = flow.Node<Claim>("verifier", KnowledgeClaimStep.Verify,
            Inputs.Of(
                ("evidence", evidences),
                ("claims", claimsWatch.Many().Readonly().Optional())),
            provenance: null,
            scope: queryScope);
        var calculations = flow.Node<Calculation>("calculator", KnowledgeCalculateStep.Run,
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
        flow.Node<ResearchTurn>("progress_evaluator", KnowledgeEvaluateTurnStep.Run,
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
        var answer = flow.Node<Answer>("answer_builder", KnowledgeAnswerSteps.Build,
            Inputs.Of(
                ("turn", answerable),
                ("evidences", evidences.Created.Many().Readonly().Optional()),
                ("claims", claimsWatch.Many().Readonly().Optional()),
                ("calculations", calculations.Created.Many().Readonly().Optional()),
                ("spreadsheets", spreadsheets.Created.Many().Readonly().Optional())),
            provenance: null,
            scope: queryScope);
        flow.Node<ResearchTurn>("answer_marker", KnowledgeAnswerSteps.MarkAnswered,
            Inputs.Of(
                ("answer", answer.Created),
                ("turn", researchPort.Readonly().Optional())),
            provenance: null,
            priority: 10,
            scope: queryScope);
        flow.Output(answer);
        return flow;
    }
}
