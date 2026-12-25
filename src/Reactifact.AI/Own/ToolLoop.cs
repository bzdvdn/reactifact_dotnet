using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned agent tool loop over <see cref="ILLMProvider"/> and
/// <see cref="LLMTool"/>: calls the model, executes requested tools, feeds
/// results back and repeats until a final answer, an approval pause or a
/// budget limit. Approval pauses are resumable through <see cref="ResumeAsync"/>.
/// </summary>
public static partial class ToolLoop
{
    /// <summary>Runs a new tool loop starting from the supplied transcript.</summary>
    public static Task<ToolLoopResult> RunAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMMessage> messages,
        IReadOnlyList<LLMTool> tools,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null) =>
        DriveAsync(
            provider,
            tools,
            new ToolLoopState { Messages = messages.ToArray() },
            pendingDecision: null,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);

    /// <summary>Resumes a loop paused in <see cref="ToolLoopStatus.WaitingForApproval"/> with an approval decision.</summary>
    public static Task<ToolLoopResult> ResumeAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMTool> tools,
        ToolLoopState state,
        ToolApprovalOutcome decision,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.PendingCall is null)
        {
            throw new InvalidOperationException("tool loop state has no pending approval");
        }
        if (decision == ToolApprovalOutcome.Pending)
        {
            return Task.FromResult(new ToolLoopResult { Status = ToolLoopStatus.WaitingForApproval, State = state });
        }
        return DriveAsync(
            provider,
            tools,
            state,
            decision,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);
    }

    /// <summary>
    /// Resumes a loop paused in <see cref="ToolLoopStatus.WaitingForClarification"/>
    /// with the human's answer text.
    /// </summary>
    public static Task<ToolLoopResult> ResumeClarificationAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMTool> tools,
        ToolLoopState state,
        string answer,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        CancellationToken cancellationToken = default,
        Action<string, ProgressKind, IReadOnlyDictionary<string, object?>?>? progress = null,
        Action<ToolLoopEvent>? onEvent = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer);
        if (state.PendingQuestionText is null)
        {
            throw new InvalidOperationException("tool loop state has no pending clarification");
        }
        var messages = new List<LLMMessage>(state.Messages) { LLMMessage.User(answer.Trim()) };
        var resumed = state with
        {
            Messages = messages.ToArray(),
            PendingQuestionText = null,
        };
        return DriveAsync(
            provider,
            tools,
            resumed,
            pendingDecision: null,
            options ?? new ToolLoopOptions(),
            approvalGate,
            resources ?? new RuntimeResources(),
            cancellationToken,
            progress,
            onEvent);
    }

    /// <summary>
    /// Runs a loop and yields typed lifecycle events live as they are emitted.
    /// The sequence completes after <see cref="FinalAnswerEvent"/>.
    /// </summary>
    public static async IAsyncEnumerable<ToolLoopEvent> RunEventsAsync(
        ILLMProvider provider,
        IReadOnlyList<LLMMessage> messages,
        IReadOnlyList<LLMTool> tools,
        ToolLoopOptions? options = null,
        IToolApprovalGate? approvalGate = null,
        RuntimeResources? resources = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<ToolLoopEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        var run = Task.Run(async () =>
        {
            try
            {
                await RunAsync(
                    provider,
                    messages,
                    tools,
                    options,
                    approvalGate,
                    resources,
                    cancellationToken,
                    progress: null,
                    onEvent: item => channel.Writer.TryWrite(item)).ConfigureAwait(false);
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, CancellationToken.None);
        await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
        await run.ConfigureAwait(false);
    }

}
