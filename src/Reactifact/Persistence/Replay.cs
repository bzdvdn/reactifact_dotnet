namespace Reactifact;

/// <summary>
/// Deterministic replay verification: snapshot the seed context, run it,
/// restore the snapshot and run it again, then compare outcomes and hashes.
/// </summary>
public static class Replay
{
    /// <summary>Runs and replays the application, optionally checking the expected hash.</summary>
    public static async Task<ReplayReport> VerifyAsync(
        Application application,
        Context seedContext,
        string? expectedHash = null,
        Budget? budget = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(seedContext);
        var seedJson = ContextSerializer.ToJson(seedContext);
        var first = await application.RunAsync(seedContext, budget, cancellationToken).ConfigureAwait(false);
        var restoredSeed = ContextSerializer.FromJson(seedJson);
        var second = await application.RunAsync(restoredSeed, budget, cancellationToken).ConfigureAwait(false);
        var verified = first.Hash == second.Hash &&
                       first.Outcome == second.Outcome &&
                       (expectedHash is null || first.Hash == expectedHash);
        return new ReplayReport
        {
            Verified = verified,
            ExpectedHash = expectedHash ?? "",
            ActualHash = first.Hash,
            ReplayedHash = second.Hash,
            FirstOutcome = first.Outcome,
            ReplayOutcome = second.Outcome,
            Runs = second.Runs,
        };
    }

    /// <summary>Synchronously runs and replays the application.</summary>
    public static ReplayReport Verify(
        Application application,
        Context seedContext,
        string? expectedHash = null,
        Budget? budget = null) =>
        VerifyAsync(application, seedContext, expectedHash, budget).GetAwaiter().GetResult();
}
