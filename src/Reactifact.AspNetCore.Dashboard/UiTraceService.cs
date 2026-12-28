using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

/// <summary>Query, annotation and compatibility API logic for the trace dashboard.</summary>
internal sealed partial class UiTraceService
{
    private readonly ITraceStore _store;
    private readonly ITraceQueryStore? _query;
    private readonly ITraceReviewStore? _review;
    private readonly IAsyncTraceDeletionStore? _deletion;
    private readonly IReadOnlyList<TraceColumn> _columns;
    private readonly TraceReadOptions _readOptions;
    private readonly SemaphoreSlim _readGate;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _tagColors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _annotations =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _deleted = new(StringComparer.Ordinal);

    public UiTraceService(
        ITraceStore store,
        IReadOnlyList<TraceColumn>? columns = null,
        TraceReadOptions? readOptions = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _query = store as ITraceQueryStore;
        _review = store as ITraceReviewStore;
        _deletion = store as IAsyncTraceDeletionStore;
        _columns = columns ?? [];
        _readOptions = (readOptions ?? new TraceReadOptions()).Normalize();
        _readGate = new SemaphoreSlim(_readOptions.MaxConcurrentReads, _readOptions.MaxConcurrentReads);
    }

    private sealed class QuestionState
    {
        public required string Id { get; init; }
        public int Version { get; set; }
        public string Question { get; set; } = "";
        public string Kind { get; set; } = "question";
        public object? Notes { get; set; }
        public bool Answered { get; set; }
        public object? ResolutionData { get; set; }
        public object? ResolutionSchema { get; set; }
        public DateTimeOffset? ResolvedAt { get; set; }
        public DateTimeOffset? AskedAt { get; set; }
        public string AskedRunId { get; set; } = "";
        public string AnsweredRunId { get; set; } = "";
        public string AskedAgent { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Scope { get; set; } = "";
        public string AnswerArtifactId { get; set; } = "";
    }

    private sealed class SessionState
    {
        public Dictionary<string, QuestionState> Questions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> Answers { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> AnswerByQuestion { get; } = new(StringComparer.Ordinal);
    }
}
