using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Flow recipe mounting a tool loop as a node. Approval pauses are persisted
/// in <see cref="PendingQuestion"/> notes and resumed on the next generation
/// after <see cref="ToolApprovalAnswer"/> is committed by the HITL bridge.
/// </summary>
public static class ToolAgentFlowExtensions
{
    private const string StateNote = "toolLoopState";
    private const string AgentNote = "agent";
    private const string SourceNote = "sourceId";
    private const string ToolNote = "tool";
    private const string CallNote = "toolCallId";

    /// <summary>
    /// Mounts a tool-agent node that consumes <typeparamref name="TSource"/>,
    /// calls the configured <see cref="ILLMProvider"/> with <paramref name="tools"/>
    /// and emits <see cref="ToolAgentReply"/>. When a tool requires approval and
    /// <see cref="ToolAgentOptions.Hitl"/> is enabled, the node commits a
    /// <see cref="PendingQuestion"/> whose answer type is
    /// <see cref="ToolApprovalAnswer"/>; on the next run after resolution the
    /// loop resumes from the saved state.
    /// </summary>
    /// <param name="flow">Flow receiving the node.</param>
    /// <param name="name">Node name prefix.</param>
    /// <param name="source">Source port carrying the user request or task description.</param>
    /// <param name="tools">Tools exposed to the model and executable by the loop.</param>
    /// <param name="goal">Maps the source payload to the initial user message; defaults to <c>ToString()</c>.</param>
    /// <param name="options">Optional loop/approval configuration.</param>
    public static NodeHandle<ToolAgentReply> AddToolAgent<TSource>(
        this Flow flow,
        string name,
        Port<TSource> source,
        IReadOnlyList<LLMTool> tools,
        Func<TSource, string>? goal = null,
        ToolAgentOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tools);
        var effective = options ?? new ToolAgentOptions();
        var approvalPort = flow.Watch<ToolApprovalAnswer>($"{name}:approval").Optional();
        var clarifyPort = flow.Watch<ToolClarifyAnswer>($"{name}:clarify").Optional();
        var questionPort = flow.Watch<PendingQuestion>($"{name}:question").Readonly().Optional();
        var inputs = Inputs.Of(
            ("source", source),
            ("approval", approvalPort),
            ("clarify", clarifyPort),
            ("question", questionPort));

        return flow.Node<ToolAgentReply>(
            $"{name}:tool",
            async ctx => await RunAgentAsync(ctx, name, tools, goal, effective, approvalPort).ConfigureAwait(false),
            inputs,
            priority: effective.Priority);
    }

    private static async Task<NodeOutput<ToolAgentReply>> RunAgentAsync<TSource>(
        NodeContext ctx,
        string name,
        IReadOnlyList<LLMTool> tools,
        Func<TSource, string>? goal,
        ToolAgentOptions options,
        Port<ToolApprovalAnswer> approvalPort)
    {
        var provider = options.Provider ?? ctx.Resources.Require<ILLMProvider>();
        var loopOptions = new ToolLoopOptions
        {
            MaxIterations = options.MaxIterations,
            MaxToolCalls = options.MaxToolCalls,
            Model = options.Model,
            SystemPrompt = options.SystemPrompt,
            Temperature = options.Temperature,
            MaxOutputTokens = options.MaxOutputTokens,
            Stream = options.Stream,
            FinalAnswerOnBudget = options.FinalAnswerOnBudget,
            MaxObservationChars = options.MaxObservationChars,
            KeepRecentObservations = options.KeepRecentObservations,
            ToolPolicy = options.ToolPolicy,
            OnEvent = options.OnEvent,
            AllowClarify = options.Hitl,
            MaxAsks = options.MaxAsks,
            Budget = options.Budget,
            Pricer = options.Pricer,
            QuotaKey = options.QuotaKey,
            ThinkingMessage = options.ThinkingMessage ?? "Thinking…",
            RunningToolMessage = options.RunningToolMessage ?? "Running tool '{tool}'…",
            ResumingToolMessage = options.ResumingToolMessage ?? "Resuming tool '{tool}'…",
            WaitingForApprovalMessage = options.WaitingForApprovalMessage ?? "Waiting for approval: {tool}",
        };
        var gate = options.Hitl
            ? options.ApprovalGate
            : options.ApprovalGate ?? new DelegateToolApprovalGate((_, _) => ToolApprovalOutcome.Denied);

        var trigger = ctx.Trigger;
        if (trigger is not null &&
            trigger.ArtifactType == typeof(ToolApprovalAnswer) &&
            trigger.ArtifactId.StartsWith(
                ArtifactTypes.PrefixOf(typeof(ToolApprovalAnswer)) + ":",
                StringComparison.Ordinal))
        {
            var questionId = trigger.ArtifactId[(ArtifactTypes.PrefixOf(typeof(ToolApprovalAnswer)).Length + 1)..];
            var question = ctx.Context.Get<PendingQuestion>(questionId)
                           ?? throw new InvalidOperationException(
                               $"approval answer '{trigger.ArtifactId}' has no question '{questionId}'");
            var state = ReadState(question.Data, questionId);
            var answer = ctx.Context.Get<ToolApprovalAnswer>(trigger.ArtifactId)?.Data
                         ?? throw new InvalidOperationException(
                             $"approval answer '{trigger.ArtifactId}' is unavailable");
            var decision = answer.Approved ? ToolApprovalOutcome.Approved : ToolApprovalOutcome.Denied;
            ReactifactLog.CreateLogger(ctx.Resources, "Reactifact.AI.ToolAgent").LogInformation(
                "approval answered agent={Agent} approved={Approved}", name, answer.Approved);
            var resumed = await ToolLoop.ResumeAsync(
                provider, tools, state, decision, loopOptions, gate, ctx.Resources, ctx.CancellationToken,
                (message, kind, data) => ctx.Progress(message, kind, data), options.OnEvent)
                .ConfigureAwait(false);
            return await ToOutputAsync(
                resumed, name, ctx, tools, options, loopOptions, gate).ConfigureAwait(false);
        }

        if (trigger is not null &&
            trigger.ArtifactType == typeof(ToolClarifyAnswer) &&
            trigger.ArtifactId.StartsWith(
                ArtifactTypes.PrefixOf(typeof(ToolClarifyAnswer)) + ":", StringComparison.Ordinal))
        {
            var questionId = trigger.ArtifactId[(ArtifactTypes.PrefixOf(typeof(ToolClarifyAnswer)).Length + 1)..];
            var question = ctx.Context.Get<PendingQuestion>(questionId)
                           ?? throw new InvalidOperationException(
                               $"clarification answer '{trigger.ArtifactId}' has no question '{questionId}'");
            var state = ReadState(question.Data, questionId);
            var answer = ctx.Context.Get<ToolClarifyAnswer>(trigger.ArtifactId)?.Data.Answer
                         ?? throw new InvalidOperationException(
                             $"clarification answer '{trigger.ArtifactId}' is unavailable");
            ReactifactLog.CreateLogger(ctx.Resources, "Reactifact.AI.ToolAgent").LogInformation(
                "clarification answered agent={Agent}", name);
            if (options.ResumeAnnounce is not null)
            {
                ctx.Progress(options.ResumeAnnounce(answer), ProgressKind.Status);
            }
            var resumed = await ToolLoop.ResumeClarificationAsync(
                provider, tools, state, answer, loopOptions, gate, ctx.Resources, ctx.CancellationToken,
                (message, kind, data) => ctx.Progress(message, kind, data), options.OnEvent)
                .ConfigureAwait(false);
            return await ToOutputAsync(
                resumed, name, ctx, tools, options, loopOptions, gate).ConfigureAwait(false);
        }

        var sourceArtifact = ctx.Get<TSource>("source");
        var prompt = goal is not null ? goal(sourceArtifact.Data) : sourceArtifact.Data?.ToString() ?? "";
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User(prompt)],
            tools,
            loopOptions,
            gate,
            ctx.Resources,
            ctx.CancellationToken,
            (message, kind, data) => ctx.Progress(message, kind, data),
            options.OnEvent).ConfigureAwait(false);
        return await ToOutputAsync(
            result, name, ctx, tools, options, loopOptions, gate, sourceArtifact.Id).ConfigureAwait(false);
    }

    private static async Task<NodeOutput<ToolAgentReply>> ToOutputAsync(
        ToolLoopResult result,
        string name,
        NodeContext ctx,
        IReadOnlyList<LLMTool> tools,
        ToolAgentOptions options,
        ToolLoopOptions loopOptions,
        IToolApprovalGate? gate,
        string? sourceId = null)
    {
        if (result.Status == ToolLoopStatus.WaitingForClarification)
        {
            if (!options.Hitl)
            {
                return NodeOutput<ToolAgentReply>.None;
            }
            var source = sourceId ?? ReadSourceId(result.State, ctx);
            var asks = result.State.Asks;
            var questionId = $"tool-clarify:{name}:{source}:{result.State.Iterations}:{asks}";
            ArtifactTypes.Register<ToolClarifyAnswer>();
            var question = new PendingQuestion
            {
                Question = string.IsNullOrWhiteSpace(result.PendingQuestion)
                    ? "Please provide the missing information."
                    : result.PendingQuestion,
                Kind = QuestionKind.Clarify,
                AnswerTypeId = ArtifactTypes.IdOf<ToolClarifyAnswer>(),
                Status = QuestionStatus.Pending,
                Notes = new Dictionary<string, object?>
                {
                    [AgentNote] = name,
                    [SourceNote] = source,
                    [StateNote] = JsonSerializer.Serialize(result.State, JsonDefaults.Options),
                },
            };
            ctx.Effects.Create(question, questionId);
            ReactifactLog.CreateLogger(ctx.Resources, "Reactifact.AI.ToolAgent").LogInformation(
                "clarification paused agent={Agent} asks={Asks} question_id={QuestionId}",
                name, result.State.Asks, questionId);
            return NodeOutput<ToolAgentReply>.None;
        }
        while (result.Status == ToolLoopStatus.WaitingForApproval)
        {
            var pending = result.PendingCall
                          ?? throw new InvalidOperationException("tool loop is waiting without a pending call");
            if (!options.Hitl)
            {
                var denied = await ToolLoop.ResumeAsync(
                    options.Provider ?? ctx.Resources.Require<ILLMProvider>(),
                    tools,
                    result.State,
                    ToolApprovalOutcome.Denied,
                    loopOptions,
                    gate,
                    ctx.Resources,
                    ctx.CancellationToken,
                    (message, kind, data) => ctx.Progress(message, kind, data),
                    options.OnEvent).ConfigureAwait(false);
                result = denied;
                continue;
            }
            var source = sourceId ?? ReadSourceId(result.State, ctx);
            var questionId = $"tool-question:{name}:{source}:{result.State.Iterations}:{pending.Id}";
            var question = BuildQuestion(name, pending, result.State, source, options, tools, questionId);
            ctx.Effects.Create(question, questionId);
            ReactifactLog.CreateLogger(ctx.Resources, "Reactifact.AI.ToolAgent").LogInformation(
                "approval paused agent={Agent} tool={Tool} question_id={QuestionId}",
                name, pending.Name, questionId);
            return NodeOutput<ToolAgentReply>.None;
        }
        var reply = new ToolAgentReply(
            result.Status,
            result.FinalText ?? "",
            result.State.Messages,
            result.State.Iterations,
            result.State.ToolCallsExecuted)
        {
            Observations = result.Observations,
            StopReason = result.StopReason,
            BudgetSource = result.BudgetSource,
            PromptTokens = result.PromptTokens,
            CompletionTokens = result.CompletionTokens,
            Cost = result.Cost,
        };
        return reply;
    }

    private static PendingQuestion BuildQuestion(
        string name,
        LLMToolCall pending,
        ToolLoopState state,
        string sourceId,
        ToolAgentOptions options,
        IReadOnlyList<LLMTool> tools,
        string questionId)
    {
        var tool = tools.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, pending.Name, StringComparison.Ordinal));
        var text = options.QuestionText is not null
            ? options.QuestionText(tool ?? new LLMTool
            {
                Name = pending.Name,
                Handler = (_, _, _) => ValueTask.FromResult<object?>(null),
            }, pending)
            : $"Approve tool '{pending.Name}' with arguments {pending.ArgumentsJson}?";
        ArtifactTypes.Register<ToolApprovalAnswer>();
        return new PendingQuestion
        {
            Question = text,
            Kind = QuestionKind.Approval,
            AnswerTypeId = ArtifactTypes.IdOf<ToolApprovalAnswer>(),
            Status = QuestionStatus.Pending,
            Notes = new Dictionary<string, object?>
            {
                [AgentNote] = name,
                [SourceNote] = sourceId,
                [ToolNote] = pending.Name,
                [CallNote] = pending.Id,
                [StateNote] = JsonSerializer.Serialize(state, JsonDefaults.Options),
            },
        };
    }

    private static string ReadSourceId(ToolLoopState state, NodeContext ctx)
    {
        var questions = ctx.Context.List<PendingQuestion>();
        for (var i = questions.Count - 1; i >= 0; i--)
        {
            if (questions[i].Data.Notes is { } notes &&
                notes.TryGetValue(AgentNote, out var agent) &&
                agent is string agentName &&
                agentName == ctx.NodeName[..^":tool".Length] &&
                notes.TryGetValue(SourceNote, out var source))
            {
                return source as string ?? source?.ToString() ?? "unknown";
            }
        }
        return "unknown";
    }

    private static ToolLoopState ReadState(PendingQuestion question, string questionId)
    {
        if (question.Notes is null ||
            !question.Notes.TryGetValue(StateNote, out var raw) ||
            raw is null)
        {
            throw new InvalidOperationException(
                $"tool approval question '{questionId}' has no saved {StateNote}");
        }
        var json = raw switch
        {
            string text => text,
            JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString()!,
            JsonElement element => element.GetRawText(),
            _ => raw.ToString() ?? "",
        };
        return JsonSerializer.Deserialize<ToolLoopState>(json, JsonDefaults.Options)
               ?? throw new InvalidOperationException(
                   $"tool approval question '{questionId}' has an invalid {StateNote}");
    }
}
