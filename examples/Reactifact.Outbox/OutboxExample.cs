using Reactifact;

namespace Reactifact.OutboxExample;

/// <summary>
/// The outbox demo: state committed first, external notification performed
/// after commit once per idempotency key across edits, retries, merges and replay.
/// </summary>
public static class OutboxExample
{
    private const string ActionId = "action:notify:42";

    /// <summary>Runs all seven deterministic outbox scenarios.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.Outbox — one intent, one send

                Usage:
                  dotnet run --project examples/Reactifact.Outbox
                """).ConfigureAwait(false);
            return 0;
        }
        ArtifactTypes.Register<Order>();
        ArtifactTypes.Register<Receipt>();
        ArtifactTypes.Register<NotifyPayload>();

        await output.WriteLineAsync("outbox — one intent, one send, even across retries, replays and merges\n").ConfigureAwait(false);

        // 1. commit -> dispatch
        var (context, log) = await HappyPathAsync().ConfigureAwait(false);
        var action = context.Require<PendingAction>(ActionId);
        if (action.Data.Status != ActionStatus.Dispatched || !log.Keys.SequenceEqual(["notify:42"]))
        {
            await error.WriteLineAsync("case 1 failed: expected exactly one delivered notification").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("1. commit -> dispatch").ConfigureAwait(false);
        await output.WriteLineAsync("   the step wrote a PendingAction; the dispatcher sent after the commit.").ConfigureAwait(false);
        await output.WriteLineAsync($"   sent=[{string.Join(", ", log.Keys)}] action.status={StatusName(action.Data.Status)}").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] the step did no I/O itself; exactly one send.\n").ConfigureAwait(false);

        // 2. re-derivation
        var secondLog = new SentLog();
        context.Update("order:42", new Order("42", "ada@example.com", 130.0));
        var rederivedApp = BuildApp(Flow(), new RecordingDispatcher(secondLog));
        await rederivedApp.RunAsync(context).ConfigureAwait(false);
        if (log.Keys.Count != 1 || secondLog.Keys.Count != 0)
        {
            await error.WriteLineAsync("case 2 failed: re-derivation must not resend").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("2. re-derivation (a later edit re-runs the step)").ConfigureAwait(false);
        await output.WriteLineAsync($"   first run sent {log.Keys.Count}; the re-run sent {secondLog.Keys.Count}.").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] stable key -> the re-run created no new intent.\n").ConfigureAwait(false);

        // 3. same generation (two producers)
        var sameLog = new SentLog();
        var sameContext = new Context();
        sameContext.Create(new Order("7", "ada@example.com", 125.0), "order:7");
        await BuildApp(DuplicateFlow(), new RecordingDispatcher(sameLog)).RunAsync(sameContext).ConfigureAwait(false);
        var sameActions = sameContext.List<PendingAction>();
        if (sameLog.Keys.Count != 1 || sameActions.Count != 1)
        {
            await error.WriteLineAsync("case 3 failed: outbox must dedupe two producers").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("3. same generation (two producers, one event)").ConfigureAwait(false);
        await output.WriteLineAsync($"   producers=2 intents={sameActions.Count} sent={sameLog.Keys.Count}").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] the outbox deduped at drain; one delivery.\n").ConfigureAwait(false);

        // 4. two merged branches
        var branchLog = new SentLog();
        var branchDispatcher = new RecordingDispatcher(branchLog);
        var left = new Context();
        var right = new Context();
        left.Create(new Order("9", "ada@example.com", 125.0), "order:9");
        right.Create(new Order("9", "ada@example.com", 125.0), "order:9");
        await BuildApp(Flow(), branchDispatcher).RunAsync(left).ConfigureAwait(false);
        await BuildApp(Flow(), branchDispatcher).RunAsync(right).ConfigureAwait(false);
        var merged = left.Merge(right);
        var pendingAfterMerge = merged.PendingActions().Count;
        await BuildApp(Flow(), branchDispatcher).RunAsync(merged).ConfigureAwait(false);
        if (branchLog.Keys.Count != 1 || pendingAfterMerge != 0 || merged.List<PendingAction>().Count != 1)
        {
            await error.WriteLineAsync("case 4 failed: merged branches must deliver once").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("4. two merged branches (the same intent on both forks)").ConfigureAwait(false);
        await output.WriteLineAsync($"   branches=2 intents-after-merge={merged.List<PendingAction>().Count} sent={branchLog.Keys.Count} pending-after-flush={pendingAfterMerge}").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] merge kept dispatch bookkeeping; external key gave one send.\n").ConfigureAwait(false);

        // 5. replay / serialization
        var replayContext = ContextSerializer.FromJson(ContextSerializer.ToJson(context));
        var replayLog = new SentLog();
        await BuildApp(Flow(), new RecordingDispatcher(replayLog)).RunAsync(replayContext).ConfigureAwait(false);
        var replayedAction = replayContext.Require<PendingAction>(ActionId);
        if (replayLog.Keys.Count != 0 || replayedAction.Data.Status != ActionStatus.Dispatched)
        {
            await error.WriteLineAsync("case 5 failed: replay must not resend").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("5. replay (reconstruct state, do not act again)").ConfigureAwait(false);
        await output.WriteLineAsync($"   sent before replay=1 after={replayLog.Keys.Count}").ConfigureAwait(false);
        await output.WriteLineAsync($"   replayed state: dispatched={replayContext.List<PendingAction>().Count(item => item.Data.Status == ActionStatus.Dispatched)} pending={replayContext.PendingActions().Count}").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] replay rebuilt the state without re-sending anything.\n").ConfigureAwait(false);

        // 6. failure -> retry
        var failureLog = new SentLog();
        var failureDispatcher = new RecordingDispatcher(failureLog, failFirst: true);
        var failureContext = new Context();
        failureContext.Create(new Order("55", "ada@example.com", 125.0), "order:55");
        var failureApp = BuildApp(Flow(), failureDispatcher);
        var raised = "";
        try
        {
            await failureApp.RunAsync(failureContext).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            raised = ex.Message;
        }
        var failedAction = failureContext.Require<PendingAction>("action:notify:55");
        var failedStatus = failedAction.Data.Status;
        if (failedStatus != ActionStatus.Failed || !raised.Contains("smtp", StringComparison.Ordinal))
        {
            await error.WriteLineAsync("case 6 failed: first dispatch must be recorded as failed").ConfigureAwait(false);
            return 1;
        }
        failureContext.RetryAction(failedAction.Id);
        await failureApp.RunAsync(failureContext).ConfigureAwait(false);
        var retriedAction = failureContext.Require<PendingAction>("action:notify:55");
        if (retriedAction.Data.Status != ActionStatus.Dispatched || failureLog.Keys.Count != 1)
        {
            await error.WriteLineAsync("case 6 failed: retry must deliver exactly once").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("6. failure -> retry (a failed dispatch is state, not a lost effect)").ConfigureAwait(false);
        await output.WriteLineAsync($"   first dispatch raised '{raised}'; status was '{StatusName(failedStatus)}'").ConfigureAwait(false);
        await output.WriteLineAsync($"   after retry_action + flush: status={StatusName(retriedAction.Data.Status)} sent=[{string.Join(", ", failureLog.Keys)}]").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] the failure stayed visible and retry delivered exactly once.\n").ConfigureAwait(false);

        // 7. app-owned retry wrapper
        var retryLog = new SentLog();
        var flaky = new FlakyDispatcher(new RecordingDispatcher(retryLog), failTimes: 2);
        var retrying = new RetryingDispatcher(flaky, attempts: 3);
        var retryContext = new Context();
        retryContext.Create(new Order("77", "ada@example.com", 125.0), "order:77");
        await BuildApp(Flow(), retrying).RunAsync(retryContext).ConfigureAwait(false);
        var appRetryAction = retryContext.Require<PendingAction>("action:notify:77");
        if (appRetryAction.Data.Status != ActionStatus.Dispatched || appRetryAction.Data.Attempts != 0 || !retryLog.Keys.SequenceEqual(["notify:77"]))
        {
            await error.WriteLineAsync("case 7 failed: wrapper must absorb retries cleanly").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("7. app-owned retry (a wrapper around the dispatcher)").ConfigureAwait(false);
        await output.WriteLineAsync($"   a transient outage absorbed by the wrapper; status={StatusName(appRetryAction.Data.Status)} attempts={appRetryAction.Data.Attempts} sent=[{string.Join(", ", retryLog.Keys)}]").ConfigureAwait(false);
        await output.WriteLineAsync("   [confirmed] backoff/retry lived in the app; the runtime saw one clean outcome.\n").ConfigureAwait(false);

        await output.WriteLineAsync("The step never touched the network: state committed first, the").ConfigureAwait(false);
        await output.WriteLineAsync("side effect ran after — so replay, retries and merged branches can").ConfigureAwait(false);
        await output.WriteLineAsync("reconstruct the decision without repeating the action.").ConfigureAwait(false);
        return 0;
    }

    private static Flow Flow()
    {
        var flow = new Flow("outbox");
        var order = flow.Input<Order>();
        var receipt = flow.Node<Receipt>("process_order", ProcessOrder, Inputs.Of(("order", order)));
        flow.Output(receipt);
        return flow;
    }

    private static Flow DuplicateFlow()
    {
        var flow = new Flow("outbox:duplicate");
        var order = flow.Input<Order>();
        flow.Output(flow.Node<Receipt>("process_order", ProcessOrder, Inputs.Of(("order", order))));
        flow.Output(flow.Node<Receipt>("process_order_mirror", ProcessOrderMirror, Inputs.Of(("order", order))));
        return flow;
    }

    private static Linked<Receipt> ProcessOrder(Artifact<Order> order, Outbox outbox)
    {
        Enqueue(order, outbox);
        return new Linked<Receipt>(new Receipt(order.Data.Id, $"order {order.Data.Id} confirmed"), $"receipt:{order.Data.Id}");
    }

    private static Linked<Receipt> ProcessOrderMirror(Artifact<Order> order, Outbox outbox)
    {
        Enqueue(order, outbox);
        return new Linked<Receipt>(new Receipt(order.Data.Id, $"order {order.Data.Id} confirmed"), $"receipt:{order.Data.Id}");
    }

    private static void Enqueue(Artifact<Order> order, Outbox outbox)
    {
        outbox.Enqueue(
            new NotifyPayload(order.Data.Customer, order.Data.Id, order.Data.Total),
            $"notify:{order.Data.Id}",
            kind: "notify",
            id: $"action:notify:{order.Data.Id}");
    }

    private static Application BuildApp(Flow flow, IOutboxDispatcher dispatcher) =>
        flow.BuildApplication(new RunConfig
        {
            Dispatcher = dispatcher,
            Budget = new Budget { MaxRuns = 20 },
        });

    private static async Task<(Context Context, SentLog Log)> HappyPathAsync()
    {
        var log = new SentLog();
        var context = new Context();
        context.Create(new Order("42", "ada@example.com", 125.0), "order:42");
        await BuildApp(Flow(), new RecordingDispatcher(log)).RunAsync(context).ConfigureAwait(false);
        return (context, log);
    }

    private static string StatusName(ActionStatus status) => status.ToString().ToLowerInvariant();
}

internal sealed class SentLog
{
    private readonly List<string> _keys = [];
    private readonly object _gate = new();

    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_gate)
            {
                return _keys.ToArray();
            }
        }
    }

    public bool Add(string key)
    {
        lock (_gate)
        {
            if (_keys.Contains(key))
            {
                return false;
            }
            _keys.Add(key);
            return true;
        }
    }
}

internal sealed class RecordingDispatcher : IOutboxDispatcher
{
    private readonly SentLog _log;
    private bool _failNext;

    public RecordingDispatcher(SentLog log, bool failFirst = false)
    {
        _log = log;
        _failNext = failFirst;
    }

    public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_failNext)
        {
            _failNext = false;
            throw new InvalidOperationException("smtp temporarily unavailable");
        }
        _log.Add(action.Data.IdempotencyKey);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FlakyDispatcher : IOutboxDispatcher
{
    private readonly IOutboxDispatcher _inner;
    private int _remaining;

    public FlakyDispatcher(IOutboxDispatcher inner, int failTimes)
    {
        _inner = inner;
        _remaining = failTimes;
    }

    public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
    {
        if (_remaining > 0)
        {
            _remaining--;
            throw new InvalidOperationException("smtp temporarily unavailable");
        }
        return _inner.DispatchAsync(action, cancellationToken);
    }
}

internal sealed class RetryingDispatcher : IOutboxDispatcher
{
    private readonly IOutboxDispatcher _inner;
    private readonly int _attempts;

    public RetryingDispatcher(IOutboxDispatcher inner, int attempts)
    {
        _inner = inner;
        _attempts = attempts;
    }

    public async ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= _attempts; attempt++)
        {
            try
            {
                await _inner.DispatchAsync(action, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
            }
        }
        throw last ?? new InvalidOperationException("dispatch failed");
    }
}
