using Reactifact.AI;

namespace Reactifact.Support;

/// <summary>
/// Assembly of the Northstar support flow: typed question → order/policy lookup
/// → deterministic refund decision → reply or manager approval → finalize.
/// Node steps live in <c>Steps/</c>; domain and approval helpers live in <c>Domain/</c>.
/// </summary>
public static class SupportFlow
{
    public static string DefaultDataDir => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>
    /// Pre-registered expectations for the deterministic decision step. They are
    /// checked before commit; the content-addressed manifest is seeded into the
    /// Context and surfaced in <see cref="AuditReport.ExpectationManifests"/>.
    /// </summary>
    public static IReadOnlyList<Expectation> SupportExpectations { get; } =
    [
        new Expectation
        {
            Id = "refund-non-negative",
            Description = "a refund amount is never negative",
            ArtifactType = nameof(Decision),
            Field = "amount",
            Op = ExpectationOp.Ge,
            Value = 0,
            Message = "refund amount must be non-negative",
        },
        new Expectation
        {
            Id = "refund-supported-currency",
            Description = "refund currency is one of the supported currencies",
            ArtifactType = nameof(Decision),
            Field = "currency",
            Op = ExpectationOp.In,
            Value = new[] { "USD", "EUR", "GBP" },
            Message = "refund currency must be USD, EUR or GBP",
        },
    ];

    public static RuntimeResources BuildResources(
        string? dataDir = null,
        ILLMProvider? provider = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        var data = dataDir ?? DefaultDataDir;
        var resources = new RuntimeResources { LoggerFactory = loggerFactory };
        resources.Register(new OrderRepository(Path.Combine(data, "orders.json")));
        resources.Register(new PolicyBook(data));
        if (provider is not null)
        {
            resources.Register<ILLMProvider>(provider.WithTracing());
        }
        return resources;
    }

    public static Question SeedQuestion(string text) =>
        new(text, OrderRepository.OrderIdIn(text));

    public static Application BuildApplication(
        string? dataDir = null,
        ILLMProvider? provider = null,
        bool traces = true,
        ITraceStore? traceStore = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null) =>
        BuildFlow().BuildApplication(new RunConfig
        {
            Resources = BuildResources(dataDir, provider, loggerFactory),
            Traces = traces || traceStore is not null,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 50 },
        });

    public static Flow BuildFlow()
    {
        var flow = new Flow("northstar-support");
        var question = flow.Input<Question>("question");

        var orderNode = flow.Node<Order>(
            "lookup-order",
            SupportSteps.LookupOrder,
            Inputs.Of(("question", question)),
            provenance: null);

        var policyNode = flow.Node<Policy>(
            "retrieve-policy",
            SupportSteps.RetrievePolicy,
            Inputs.Of(("question", question)),
            provenance: null);

        var (orderJoined, policyJoined) = flow.Join<Order, Policy>(
            orderNode,
            policyNode,
            order => order.QueryId,
            policy => policy.QueryId,
            debounce: true);

        var decisionNode = flow.Node<Decision>(
            "decide",
            SupportSteps.Decide,
            Inputs.Of(("order", orderJoined), ("policy", policyJoined)),
            provenance: null,
            expectations: SupportExpectations,
            onExpectationViolation: ExpectationAction.Block);

        var replyNode = flow.Node<Reply>(
            "reply",
            SupportSteps.Reply,
            Inputs.Of(
                ("decision", decisionNode),
                ("order", orderNode.Readonly()),
                ("policy", policyNode.Readonly())),
            provenance: null);

        var approvalPort = flow.Watch<ApprovalDecision>("approval");
        var finalizeNode = flow.Node<Reply>(
            "finalize",
            SupportSteps.Finalize,
            Inputs.Of(
                ("answer", approvalPort),
                ("decision", decisionNode.Readonly()),
                ("order", orderNode.Readonly()),
                ("policy", policyNode.Readonly())),
            provenance: null);

        flow.Output(replyNode);
        flow.Output(finalizeNode);
        return flow;
    }

    /// <summary>Deterministic refund decision for one order and policy.</summary>
    public static Decision Decide(Order order, Policy policy, string orderArtifactId) =>
        SupportDomain.Decide(order, policy);

    /// <summary>
    /// External refund idempotency key derived only from the business order id.
    /// Policy changes stay in the Decision hash and approval binding, not in
    /// the uniqueness key.
    /// </summary>
    public static string RefundKey(string orderId) => SupportDomain.RefundKey(orderId);

    /// <summary>
    /// <see cref="ApprovalState.Stale"/>, <see cref="ApprovalState.Expired"/> or
    /// <see cref="ApprovalState.Unverifiable"/> when an approval cannot be
    /// applied; null for a valid current-scheme approval.
    /// </summary>
    public static ApprovalState? GetApprovalState(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null) =>
        SupportApproval.Check(question, decision, now).State;

    /// <summary>
    /// Why an approval may not be applied to <paramref name="decision"/>
    /// (empty string when valid). The approval is bound to the exact decision
    /// content hash, its algorithm/canonicalization tags and a TTL.
    /// </summary>
    public static string ApprovalRejection(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null) =>
        SupportApproval.Check(question, decision, now).Problem;

    /// <summary>Formats a money amount with its currency symbol.</summary>
    public static string Money(double amount, string currency) => SupportReplyComposer.Money(amount, currency);

    /// <summary>Composes the deterministic support reply without an LLM.</summary>
    public static string DeterministicReply(
        Decision decision,
        Order order,
        Policy policy,
        ApprovalDecision? manager = null) =>
        SupportReplyComposer.DeterministicReply(decision, order, policy, manager);
}
