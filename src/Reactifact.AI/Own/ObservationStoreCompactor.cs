namespace Reactifact.AI;

/// <summary>
/// Compaction hook that stores full observations in an <see cref="IObservationStore"/>
/// and replaces older tool messages with compact <c>obs://</c> references.
/// </summary>
public sealed class ObservationStoreCompactor
{
    private readonly IObservationStore _store;
    private readonly Func<ToolObservation, string> _summary;
    private readonly Dictionary<ToolObservation, string> _ids = new(ReferenceEqualityComparer.Instance);

    /// <summary>Creates a compactor over an observation store.</summary>
    /// <param name="store">Store receiving full observations.</param>
    /// <param name="keepRecent">Number of newest observations to keep inline (default 1).</param>
    /// <param name="prefix">Reference prefix (default <c>obs://</c>).</param>
    /// <param name="summary">Optional summary formatter.</param>
    /// <param name="saveAll">When true, stores recent observations too so all are readable by id.</param>
    public ObservationStoreCompactor(
        IObservationStore store,
        int keepRecent = 1,
        string prefix = "obs://",
        Func<ToolObservation, string>? summary = null,
        bool saveAll = true)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (keepRecent < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(keepRecent), "keepRecent must be >= 0");
        }
        if (string.IsNullOrEmpty(prefix))
        {
            throw new ArgumentException("prefix must be non-empty", nameof(prefix));
        }
        KeepRecent = keepRecent;
        Prefix = prefix;
        _summary = summary ?? DefaultSummary;
        SaveAll = saveAll;
    }

    /// <summary>Number of newest observations kept inline.</summary>
    public int KeepRecent { get; }

    /// <summary>Reference prefix.</summary>
    public string Prefix { get; }

    /// <summary>When true, all observations are persisted, not only folded ones.</summary>
    public bool SaveAll { get; }

    /// <summary>Compacts a transcript by replacing older tool messages with stored references.</summary>
    public async ValueTask<IReadOnlyList<LLMMessage>> CompactAsync(
        IReadOnlyList<LLMMessage> history,
        IReadOnlyList<ToolObservation> observations,
        int roundNumber,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(observations);
        _ = roundNumber;
        if (SaveAll)
        {
            foreach (var observation in observations)
            {
                await GetIdAsync(observation, cancellationToken).ConfigureAwait(false);
            }
        }
        var recent = new HashSet<ToolObservation>(
            KeepRecent == 0 ? [] : observations.Skip(Math.Max(0, observations.Count - KeepRecent)),
            ReferenceEqualityComparer.Instance);
        var byCall = observations
            .Where(observation => !string.IsNullOrEmpty(observation.Call.Id))
            .GroupBy(observation => observation.Call.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var result = new List<LLMMessage>(history.Count);
        foreach (var message in history)
        {
            if (message.Role != LLMRole.Tool ||
                message.ToolCallId is null ||
                !byCall.TryGetValue(message.ToolCallId, out var observation) ||
                recent.Contains(observation) ||
                (message.Content ?? "").StartsWith(Prefix, StringComparison.Ordinal))
            {
                result.Add(message);
                continue;
            }
            var id = await GetIdAsync(observation, cancellationToken).ConfigureAwait(false);
            var content =
                $"{Prefix}{id} — {_summary(observation)} (full result stored; read with read_observation if needed)";
            result.Add(message with { Content = content });
        }
        return result;
    }

    private async ValueTask<string> GetIdAsync(ToolObservation observation, CancellationToken cancellationToken)
    {
        lock (_ids)
        {
            if (_ids.TryGetValue(observation, out var existing))
            {
                return existing;
            }
        }
        var id = await _store.PutAsync(observation, cancellationToken).ConfigureAwait(false);
        lock (_ids)
        {
            _ids[observation] = id;
        }
        return id;
    }

    private static string DefaultSummary(ToolObservation observation)
    {
        var content = !string.IsNullOrEmpty(observation.ModelOutput)
            ? observation.ModelOutput
            : !string.IsNullOrEmpty(observation.Output)
                ? observation.Output
                : observation.Error;
        var excerpt = content.Length > 240 ? content[..240] + "…" : content;
        return $"{observation.Tool}: {excerpt}";
    }
}
