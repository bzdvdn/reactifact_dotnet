using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Support;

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
            async ctx =>
            {
                ctx.Progress("Looking up the order…");
                ctx.Progress("Searching the refund policy…");
                var artifact = ctx.Get<Question>(question);
                var orderId = string.IsNullOrWhiteSpace(artifact.Data.OrderId)
                    ? OrderRepository.OrderIdIn(artifact.Data.Text)
                    : artifact.Data.OrderId.ToUpperInvariant();
                var tools = LLMTools.FromObject(new OrderTools(), ctx.Resources);
                var catalog = new LLMToolCatalog(tools);
                Order? found = null;
                if (orderId.Length > 0)
                {
                    var arguments = JsonSerializer.Serialize(new { orderId }, JsonDefaults.Options);
                    found = await catalog.InvokeAsync(
                        "fetch_order", arguments, ctx.Resources, ctx.CancellationToken).ConfigureAwait(false) as Order;
                }
                var order = found is null
                    ? new Order
                    {
                        OrderId = orderId,
                        QueryId = artifact.Id,
                        Status = orderId.Length == 0 ? "missing_id" : "not_found",
                    }
                    : found with { QueryId = artifact.Id };
                return NodeOutput.Create(order, id: $"order:{order.OrderId}");
            },
            Inputs.Of(("question", question)),
            provenance: null);

        var policyNode = flow.Node<Policy>(
            "retrieve-policy",
            async ctx =>
            {
                var artifact = ctx.Get<Question>(question);
                var orderId = string.IsNullOrWhiteSpace(artifact.Data.OrderId)
                    ? OrderRepository.OrderIdIn(artifact.Data.Text)
                    : artifact.Data.OrderId.ToUpperInvariant();
                var book = ctx.Resources.Require<PolicyBook>();
                var policy = await book.LookupAsync(
                    artifact.Data.Text, orderId, artifact.Id, ctx.CancellationToken).ConfigureAwait(false);
                return NodeOutput.Create(policy, id: $"policy:{(orderId.Length > 0 ? orderId : artifact.Id)}");
            },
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
            ctx =>
            {
                ctx.Progress("Checking the refund window…");
                var orderArtifact = ctx.Get<Order>("order");
                var policy = ctx.Value<Policy>("policy");
                if (ctx.Context.List<Decision>().Any(existing =>
                        existing.Data.QueryId == orderArtifact.Data.QueryId &&
                        existing.Data.OrderId == orderArtifact.Data.OrderId))
                {
                    return NodeOutput<Decision>.None;
                }
                var decision = Decide(orderArtifact.Data, policy, orderArtifact.Id);
                return NodeOutput.Create(decision, id: $"decision:{decision.OrderId}");
            },
            Inputs.Of(("order", orderJoined), ("policy", policyJoined)),
            provenance: null,
            expectations: SupportExpectations,
            onExpectationViolation: ExpectationAction.Block);

        var replyNode = flow.Node<Reply>(
            "reply",
            async ctx =>
            {
                var decisionArtifact = ctx.Get<Decision>("decision");
                var orderArtifact = ctx.Get<Order>("order");
                var policyArtifact = ctx.Get<Policy>("policy");
                var decision = decisionArtifact.Data;
                if (decision.NeedsApproval)
                {
                    ctx.Progress("Waiting for manager approval…");
                    var amount = Money(decision.Amount, decision.Currency);
                    return ctx.Ask<ApprovalDecision>(
                        $"A {amount} refund for order {decision.OrderId} ({orderArtifact.Data.Item}) " +
                        $"exceeds the {Money(decision.AutoRefundLimit, decision.Currency)} auto-approval limit. " +
                        "Manager approval is required — do you approve it?",
                        QuestionKind.Approval,
                        notes: new Dictionary<string, object?>
                        {
                            ["order_id"] = decision.OrderId,
                            ["amount"] = decision.Amount,
                            ["currency"] = decision.Currency,
                            ["decision_id"] = decisionArtifact.Id,
                            ["decision_hash"] = Audit.DataHash(decision),
                            ["decision_hash_algorithm"] = Audit.HashAlgorithm,
                            ["decision_hash_canonicalization"] = Audit.CanonicalizationVersion,
                            ["policy_version"] = decision.PolicyVersion,
                            ["refund_key"] = decision.RefundKey,
                            ["ttl_seconds"] = policyArtifact.Data.ApprovalTtlSeconds,
                            ["requested_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            ["citations"] = policyArtifact.Data.Citations,
                        },
                        id: $"approval:{decisionArtifact.Id}");
                }
                ctx.Progress("Composing the reply…");
                var text = await ComposeAsync(ctx, decision, orderArtifact.Data, policyArtifact.Data, null).ConfigureAwait(false);
                return NodeOutput.Create(
                    BuildReply(decision, policyArtifact.Data, text, escalated: false),
                    id: $"reply:{decisionArtifact.Id}");
            },
            Inputs.Of(
                ("decision", decisionNode),
                ("order", orderNode.Readonly()),
                ("policy", policyNode.Readonly())),
            provenance: null);

        var approvalPort = flow.Watch<ApprovalDecision>("approval");
        var finalizeNode = flow.Node<Reply>(
            "finalize",
            async ctx =>
            {
                var answerArtifact = ctx.Get<ApprovalDecision>("answer");
                var answer = answerArtifact.Data;
                ctx.Progress(answer.Allows ? "Finalizing the approved refund…" : "Recording the decision…");
                var decisionArtifact = ctx.Get<Decision>("decision");
                var orderArtifact = ctx.Get<Order>("order");
                var policyArtifact = ctx.Get<Policy>("policy");
                var questionId = QuestionIdOf(answerArtifact.Id);
                var questionArtifact = questionId.Length > 0
                    ? ctx.Context.Get<PendingQuestion>(questionId)
                    : null;
                var (state, problem, verifiedWith) = questionArtifact is null
                    ? (ApprovalState.Stale, "the approval question is no longer available", "")
                    : ApprovalProblem(questionArtifact, decisionArtifact);
                if (problem.Length > 0)
                {
                    ctx.Progress("The approval no longer matches the decision…");
                    var prefix = state == ApprovalState.Unverifiable
                        ? "I couldn't verify that approval"
                        : "I couldn't apply that approval";
                    var invalid = new Reply
                    {
                        OrderId = decisionArtifact.Data.OrderId,
                        QueryId = decisionArtifact.Data.QueryId,
                        Text = $"{prefix}: {problem}.",
                        Amount = decisionArtifact.Data.Amount,
                        Currency = decisionArtifact.Data.Currency,
                        Approved = false,
                        NeedsApproval = false,
                        Citations = policyArtifact.Data.Citations,
                        Escalated = true,
                        ApprovalState = state,
                        ApprovalHashCanonicalization = verifiedWith,
                    };
                    return NodeOutput.Create(
                        invalid,
                        id: $"reply:invalid-approval:{decisionArtifact.Id}",
                        links:
                        [
                            new ProvenanceLink(Relations.SupportedBy, decisionArtifact),
                            new ProvenanceLink(Relations.SupportedBy, answerArtifact),
                        ]);
                }
                var text = await ComposeAsync(
                    ctx, decisionArtifact.Data, orderArtifact.Data, policyArtifact.Data, answer).ConfigureAwait(false);
                return NodeOutput.Create(
                    BuildReply(decisionArtifact.Data, policyArtifact.Data, text, escalated: true,
                        approvedOverride: answer.Allows,
                        approvalState: state ?? (answer.Allows ? ApprovalState.Approved : ApprovalState.Rejected),
                        approvalHashCanonicalization: verifiedWith),
                    id: $"reply:{decisionArtifact.Id}");
            },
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

    public static Decision Decide(Order order, Policy policy, string orderArtifactId)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(policy);
        if (order.Status == "missing_id")
        {
            return Base(false, false, 0, "I can help with a refund, but I need an order id (for example ORD-1042).");
        }
        if (order.Status == "not_found")
        {
            return Base(false, false, 0, $"I couldn't find order {order.OrderId}. Please check the id and try again.");
        }
        if (order.Status != "delivered")
        {
            return Base(false, false, 0,
                $"Order {order.OrderId} is {order.Status.Replace('_', ' ')}, so it is not ready for a refund yet.");
        }
        if (order.DaysSinceDelivery > policy.WindowDays)
        {
            return Base(false, false, 0,
                $"Order {order.OrderId} was delivered {order.DaysSinceDelivery} days ago, " +
                $"outside the {policy.WindowDays}-day refund window.");
        }
        var needsApproval = order.Total > policy.AutoRefundLimit;
        var reason = needsApproval
            ? $"{Money(order.Total, order.Currency)} exceeds the " +
              $"{Money(policy.AutoRefundLimit, order.Currency)} auto-approval limit."
            : $"The order is inside the {policy.WindowDays}-day window; " +
              $"the refund is {Money(order.Total, order.Currency)}.";
        return Base(!needsApproval, needsApproval, order.Total, reason);

        Decision Base(bool approved, bool needs, double amount, string text) => new()
        {
            OrderId = order.OrderId,
            QueryId = order.QueryId,
            Approved = approved,
            NeedsApproval = needs,
            Amount = amount,
            Currency = order.Currency,
            Reason = text,
            WindowDays = policy.WindowDays,
            AutoRefundLimit = policy.AutoRefundLimit,
            PolicyVersion = policy.PolicyVersion,
            RefundKey = RefundKey(order.OrderId),
        };
    }

    /// <summary>
    /// External refund idempotency key derived only from the business order id.
    /// Policy changes stay in the Decision hash and approval binding, not in
    /// the uniqueness key.
    /// </summary>
    public static string RefundKey(string orderId) => $"refund:{orderId}";

    /// <summary>
    /// <see cref="ApprovalState.Stale"/>, <see cref="ApprovalState.Expired"/> or
    /// <see cref="ApprovalState.Unverifiable"/> when an approval cannot be
    /// applied; null for a valid current-scheme approval.
    /// </summary>
    public static ApprovalState? GetApprovalState(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null) =>
        ApprovalProblem(question, decision, now).State;

    /// <summary>
    /// Why an approval may not be applied to <paramref name="decision"/>
    /// (empty string when valid). The approval is bound to the exact decision
    /// content hash, its algorithm/canonicalization tags and a TTL.
    /// </summary>
    public static string ApprovalRejection(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null) =>
        ApprovalProblem(question, decision, now).Problem;

    private static (ApprovalState? State, string Problem, string VerifiedCanonicalization) ApprovalProblem(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(decision);
        var data = question.Data;
        if (data.Status != QuestionStatus.Answered)
        {
            return (ApprovalState.Stale, "the approval question is no longer available", "");
        }
        var notes = data.Notes;
        var decisionId = notes is null ? "" : ReadNote(notes, "decision_id");
        if (string.IsNullOrEmpty(decisionId))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its decision binding; please re-ask or drain it", "");
        }
        if (!string.Equals(decisionId, decision.Id, StringComparison.Ordinal))
        {
            return (ApprovalState.Stale, "this approval was issued for a different decision", "");
        }
        var recordedHash = notes is null ? "" : ReadNote(notes, "decision_hash");
        if (string.IsNullOrEmpty(recordedHash))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its decision hash; please re-ask or drain it", "");
        }
        var algorithm = ReadNote(notes!, "decision_hash_algorithm");
        var canonicalization = ReadNote(notes!, "decision_hash_canonicalization");
        if (string.IsNullOrEmpty(algorithm))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its hash algorithm; please re-ask or drain it", "");
        }
        if (!string.Equals(algorithm, Audit.HashAlgorithm, StringComparison.Ordinal))
        {
            return (ApprovalState.Unverifiable,
                "the approval was bound to a different hash algorithm; please re-ask or drain it", "");
        }
        if (string.IsNullOrEmpty(canonicalization))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its hash canonicalization; please re-ask or drain it", "");
        }
        string expectedHash;
        try
        {
            expectedHash = Audit.DataHash(decision.Data, canonicalization);
        }
        catch (ArgumentException)
        {
            return (ApprovalState.Unverifiable,
                "the approval was bound to an unsupported hash canonicalization; please re-ask or drain it", "");
        }
        if (!string.Equals(recordedHash, expectedHash, StringComparison.Ordinal))
        {
            return (ApprovalState.Stale,
                "the refund decision changed while waiting for approval; please confirm the updated amount",
                canonicalization);
        }
        var ttl = ReadDouble(notes!, "ttl_seconds");
        if (ttl is > 0)
        {
            var requestedAt = ReadRequestedAt(notes!) ?? question.CreatedAt;
            var current = now ?? DateTimeOffset.UtcNow;
            if ((current - requestedAt).TotalSeconds > ttl.Value)
            {
                return (ApprovalState.Expired,
                    "the approval request expired; please start a new refund request",
                    canonicalization);
            }
        }
        return (null, "", canonicalization);
    }

    private static string QuestionIdOf(string answerArtifactId)
    {
        var prefix = ArtifactTypes.PrefixOf(typeof(ApprovalDecision)) + ":";
        return answerArtifactId.StartsWith(prefix, StringComparison.Ordinal)
            ? answerArtifactId[prefix.Length..]
            : "";
    }

    private static string ReadNote(IReadOnlyDictionary<string, object?> notes, string key) =>
        notes.TryGetValue(key, out var raw) ? raw switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? "",
            JsonElement element => element.ToString(),
            _ => raw?.ToString() ?? "",
        } : "";

    private static double? ReadDouble(IReadOnlyDictionary<string, object?> notes, string key)
    {
        if (!notes.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }
        return raw switch
        {
            int value => value,
            long value => value,
            double value => value,
            float value => value,
            decimal value => (double)value,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetDouble(out var parsed) => parsed,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static DateTimeOffset? ReadRequestedAt(IReadOnlyDictionary<string, object?> notes)
    {
        var millis = ReadDouble(notes, "requested_at");
        return millis is null
            ? null
            : DateTimeOffset.FromUnixTimeMilliseconds((long)millis.Value);
    }

    public static string Money(double amount, string currency)
    {
        var symbol = currency switch
        {
            "USD" => "$",
            "EUR" => "€",
            "GBP" => "£",
            _ => currency + " ",
        };
        return symbol + amount.ToString("N2", CultureInfo.InvariantCulture);
    }

    public static string DeterministicReply(
        Decision decision,
        Order order,
        Policy policy,
        ApprovalDecision? manager = null)
    {
        if (decision.Reason.StartsWith("I can help with a refund", StringComparison.Ordinal) ||
            decision.Reason.StartsWith("I couldn't find order", StringComparison.Ordinal))
        {
            return decision.Reason;
        }
        var amount = Money(decision.Amount, decision.Currency);
        var citations = string.Join(", ", policy.Citations);
        if (citations.Length == 0)
        {
            citations = "refund policy";
        }
        if (manager is not null && decision.NeedsApproval)
        {
            if (manager.Allows)
            {
                return $"A manager approved your {amount} refund for order {decision.OrderId} ({order.Item}). " +
                       $"It will be returned to your original payment method in 3–5 business days. Policy: {citations}.";
            }
            return $"A manager reviewed the request for order {decision.OrderId} and did not approve the {amount} refund. " +
                   $"Reason: {manager.Reason ?? "no reason recorded"}.";
        }
        if (!decision.Approved)
        {
            return $"{decision.Reason} If you think this is a mistake, I can ask a manager to review it.";
        }
        return $"Your {amount} refund for order {decision.OrderId} ({order.Item}) is approved. " +
               $"It will be returned to your original payment method in 3–5 business days. Policy: {citations}.";
    }

    private static async Task<string> ComposeAsync(
        NodeContext ctx,
        Decision decision,
        Order order,
        Policy policy,
        ApprovalDecision? manager)
    {
        var baseline = DeterministicReply(decision, order, policy, manager);
        var provider = ctx.Resources.Resolve<ILLMProvider>();
        if (provider is null)
        {
            return baseline;
        }
        try
        {
            var response = await provider.CompleteAsync(new LLMRequest
            {
                SystemPrompt =
                    "You are a concise, warm support agent. Rephrase the verified answer. " +
                    "Do not invent numbers, dates, or policy terms. Keep the exact order id and amount.",
                Messages = [LLMMessage.User(baseline)],
                MaxOutputTokens = 400,
            }, ctx.CancellationToken).ConfigureAwait(false);
            var text = response.Message.Content;
            if (string.IsNullOrWhiteSpace(text))
            {
                return baseline;
            }
            var required = new[] { decision.OrderId, Money(decision.Amount, decision.Currency) };
            if (!required.All(token => text.Contains(token, StringComparison.Ordinal)))
            {
                return baseline;
            }
            // Compare against the formatter's own literal tokens with exact
            // multiplicity/length. This rejects extra/reformatted numbers
            // ("$1,000", "€89.00"), repeated units ("$89.00 ... $89.00") and
            // bare duplicates while keeping locale/separator semantics in the
            // single formatter.
            return SameLiteralNumberTokens(text, baseline) ? text : baseline;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return baseline;
        }
    }

    // Literal numeric/currency tokens as the formatter wrote them (no digit
    // or separator normalization): "$89.00", "CHF 89.00", "1,000", "1.000".
    private static readonly Regex NumberTokenPattern = new(
        @"(?:(?:[A-Z]{3}\s*)?[$€£]\s*|[A-Z]{3}\s+)?\d[\d,]*(?:\.\d+)?",
        RegexOptions.Compiled);

    private static Dictionary<string, int> LiteralNumberTokens(string text)
    {
        var tokens = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match match in NumberTokenPattern.Matches(text))
        {
            tokens[match.Value] = tokens.TryGetValue(match.Value, out var count) ? count + 1 : 1;
        }
        return tokens;
    }

    private static bool SameLiteralNumberTokens(string left, string right)
    {
        var leftTokens = LiteralNumberTokens(left);
        var rightTokens = LiteralNumberTokens(right);
        return leftTokens.Count == rightTokens.Count &&
               leftTokens.All(pair => rightTokens.TryGetValue(pair.Key, out var count) && count == pair.Value);
    }

    private static Reply BuildReply(
        Decision decision,
        Policy policy,
        string text,
        bool escalated,
        bool? approvedOverride = null,
        ApprovalState? approvalState = null,
        string approvalHashCanonicalization = "") => new()
        {
            OrderId = decision.OrderId,
            QueryId = decision.QueryId,
            Text = text,
            Amount = decision.Amount,
            Currency = decision.Currency,
            Approved = approvedOverride ?? decision.Approved,
            NeedsApproval = false,
            Citations = policy.Citations,
            Escalated = escalated,
            ApprovalState = approvalState,
            ApprovalHashCanonicalization = approvalHashCanonicalization,
        };
}
