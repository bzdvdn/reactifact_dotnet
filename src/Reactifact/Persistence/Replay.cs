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

    /// <summary>
    /// Verifies that a same-Context retry after an <see cref="AmbiguousJoinError"/>
    /// still starts from the recorded state. A context hash mismatch raises
    /// <see cref="ReplayStateMismatch"/> by default; pass
    /// <paramref name="allowDrift"/> with a non-empty <paramref name="reason"/>
    /// to accept drifted state and mark the result <see cref="ReplayMode.FreshAfterDrift"/>.
    /// </summary>
    public static ReplayDrift VerifyState(
        AmbiguousJoinError error,
        Context context,
        bool allowDrift = false,
        string reason = "",
        string actor = "")
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(context);
        var actual = ContextHashing.ContextHash(context);
        var expected = error.ContextSha256;
        var recordedIds = error.Candidates
            .Select(item => item.ArtifactId)
            .ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();
        var changed = new List<JoinCandidateDiff>();
        foreach (var item in error.Candidates)
        {
            var current = context.Get(item.ArtifactId);
            if (current is null)
            {
                missing.Add(item.ArtifactId);
                continue;
            }
            if (current.Version != item.Version ||
                !string.Equals(current.ContentHash, item.ContentHash, StringComparison.Ordinal))
            {
                changed.Add(new JoinCandidateDiff
                {
                    ArtifactId = item.ArtifactId,
                    RecordedVersion = item.Version,
                    RecordedHash = item.ContentHash,
                    CurrentVersion = current.Version,
                    CurrentHash = current.ContentHash,
                });
            }
        }
        var added = new List<JoinCandidate>();
        if (error.ArtifactClrType is { } artifactType && error.KeySelector is { } keySelector)
        {
            foreach (var artifact in context.List(artifactType))
            {
                if (recordedIds.Contains(artifact.Id))
                {
                    continue;
                }
                bool candidateMatches;
                try
                {
                    candidateMatches = string.Equals(keySelector(artifact.Data) ?? "", error.Key, StringComparison.Ordinal);
                }
                catch (Exception)
                {
                    candidateMatches = false;
                }
                if (candidateMatches)
                {
                    added.Add(new JoinCandidate
                    {
                        ArtifactId = artifact.Id,
                        ArtifactType = artifact.DataType.Name,
                        Version = artifact.Version,
                        ContentHash = artifact.ContentHash,
                    });
                }
            }
        }
        var matches = string.Equals(actual, expected, StringComparison.Ordinal);
        var drift = new ReplayDrift
        {
            ExpectedSha256 = expected,
            ActualSha256 = actual,
            HashMatches = matches,
            Missing = missing,
            Changed = changed,
            Added = added,
            Mode = matches ? ReplayMode.Replay : ReplayMode.Drift,
        };
        if (!matches)
        {
            if (!allowDrift)
            {
                throw new ReplayStateMismatch(expected, actual, drift);
            }
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException(
                    "VerifyState(allowDrift: true) requires a non-empty reason",
                    nameof(reason));
            }
            return drift with
            {
                Mode = ReplayMode.FreshAfterDrift,
                Accepted = true,
                Reason = reason.Trim(),
                Actor = actor.Trim(),
            };
        }
        return drift with
        {
            Reason = reason.Trim(),
            Actor = actor.Trim(),
        };
    }

    /// <summary>
    /// Writes a replay check/accepted drift into the Context's provenance so
    /// <see cref="AuditReport.Replays"/> distinguishes a true replay from a
    /// drift-accepted fresh run. Rejected drift cannot be recorded.
    /// </summary>
    public static Artifact<ReplayRecord> RecordProvenance(
        Context context,
        ReplayDrift drift,
        string? artifactId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(drift);
        if (drift.Mode == ReplayMode.Drift || (!drift.HashMatches && !drift.Accepted))
        {
            throw new ArgumentException(
                "cannot record unaccepted replay drift; pass allowDrift: true and a reason to Replay.VerifyState()",
                nameof(drift));
        }
        if (drift.Accepted && string.IsNullOrWhiteSpace(drift.Reason))
        {
            throw new ArgumentException("accepted replay drift requires a non-empty reason", nameof(drift));
        }
        var record = new ReplayRecord { Drift = drift };
        var expectedPrefix = !string.IsNullOrEmpty(drift.ExpectedSha256)
            ? drift.ExpectedSha256[..Math.Min(12, drift.ExpectedSha256.Length)]
            : "none";
        var actualPrefix = !string.IsNullOrEmpty(drift.ActualSha256)
            ? drift.ActualSha256[..Math.Min(12, drift.ActualSha256.Length)]
            : "";
        var targetId = !string.IsNullOrWhiteSpace(artifactId)
            ? artifactId
            : $"replay:{expectedPrefix}:{actualPrefix}";
        var existing = context.Get(targetId);
        if (existing is Artifact<ReplayRecord> typed)
        {
            if (string.Equals(Hashing.ContentHash(typed.Data), Hashing.ContentHash(record), StringComparison.Ordinal))
            {
                return typed;
            }
            return context.Update(targetId, record);
        }
        if (existing is null)
        {
            return context.Create(record, targetId);
        }
        throw new ArtifactTypeMismatch(targetId, existing.DataType, typeof(ReplayRecord));
    }
}
