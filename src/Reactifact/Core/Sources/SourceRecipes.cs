using System.Reflection;
using System.Text;

namespace Reactifact;

/// <summary>Flow recipes for source search fan-out and lazy reference materialization.</summary>
public static class SourceRecipes
{
    /// <summary>
    /// Mounts source fan-out on <paramref name="flow"/> and returns the typed
    /// <see cref="SourceRef"/> port. Idempotent refs use
    /// <c>ref:{stable_id}:{owner_id}</c> ids; the node returns no own payload.
    /// </summary>
    public static Port<SourceRef> AddSearchSources<TSource>(
        this Flow flow,
        NodeHandle<TSource> source,
        Func<Artifact<TSource>, string>? query = null,
        Func<Artifact<TSource>, string?>? ownerId = null,
        int limit = 5,
        Func<Artifact<TSource>, string?>? queryId = null,
        Func<Artifact<TSource>, IReadOnlyDictionary<string, object?>?>? extraMetadata = null,
        Action<string>? onStart = null,
        Action<string, int>? onCount = null,
        string? provenance = null,
        string name = "search")
    {
        ArgumentNullException.ThrowIfNull(source);
        return flow.AddSearchSources(source.Created, query, ownerId, limit, queryId, extraMetadata,
            onStart, onCount, provenance, name);
    }

    /// <summary>
    /// Mounts source fan-out on <paramref name="flow"/> and returns the typed
    /// <see cref="SourceRef"/> port. <paramref name="query"/> defaults to a
    /// <c>Text</c> property or the value string; <paramref name="ownerId"/>
    /// defaults to the source artifact id.
    /// </summary>
    public static Port<SourceRef> AddSearchSources<TSource>(
        this Flow flow,
        Port<TSource> source,
        Func<Artifact<TSource>, string>? query = null,
        Func<Artifact<TSource>, string?>? ownerId = null,
        int limit = 5,
        Func<Artifact<TSource>, string?>? queryId = null,
        Func<Artifact<TSource>, IReadOnlyDictionary<string, object?>?>? extraMetadata = null,
        Action<string>? onStart = null,
        Action<string, int>? onCount = null,
        string? provenance = null,
        string name = "search")
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(source);
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be >= 1");
        }
        var handle = flow.Node<SourceRef>(
            name,
            async ctx =>
            {
                var artifact = ctx.Get<TSource>("source");
                var text = query is not null ? query(artifact) : DefaultQuery(artifact.Data);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return NodeOutput<SourceRef>.None;
                }
                var owner = ownerId is not null ? ownerId(artifact) : artifact.Id;
                if (string.IsNullOrWhiteSpace(owner))
                {
                    throw new InvalidOperationException("ownerId must resolve to a non-empty string");
                }
                var refs = await SourceSearch.SearchAsync(
                    ctx.Resources,
                    text,
                    owner,
                    limit,
                    queryId is not null ? queryId(artifact) : null,
                    extraMetadata is not null ? extraMetadata(artifact) : null,
                    onStart,
                    onCount,
                    ctx.CancellationToken).ConfigureAwait(false);
                if (refs.Count == 0)
                {
                    return NodeOutput<SourceRef>.None;
                }
                foreach (var reference in refs)
                {
                    ctx.Changes.Create(reference, SourceSearch.SourceRefId(reference, owner));
                }
                return NodeOutput<SourceRef>.None;
            },
            Inputs.Of(("source", source)),
            provenance: provenance);
        return handle.Created;
    }

    /// <summary>
    /// Mounts lazy SourceRef → document materialization. Resolves the configured
    /// source, creates the document under <c>resolved:{refId}</c> id and links it
    /// <see cref="Relations.MaterializedFrom"/> to the reference. Missing source
    /// or resolve failures are reported to <paramref name="onError"/> and return
    /// no-op.
    /// </summary>
    public static Port<TDoc> AddMaterializeDoc<TDoc>(
        this Flow flow,
        NodeHandle<SourceRef> source,
        Func<NodeContext, Artifact<SourceRef>, object?, TDoc>? docFactory = null,
        string textField = "text",
        IReadOnlyDictionary<string, string>? fieldMap = null,
        string relation = Relations.MaterializedFrom,
        bool refresh = true,
        Action<SourceRef, Exception?>? onError = null,
        string? provenance = null,
        string name = "materialize",
        bool capture = false,
        ExtractorIdentity? extractor = null,
        ICaptureStore? captureStore = null,
        Action<SourceCapture>? onCapture = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return flow.AddMaterializeDoc(source.Created, docFactory, textField, fieldMap, relation, refresh,
            onError, provenance, name, capture, extractor, captureStore, onCapture);
    }

    /// <summary>
    /// Mounts lazy SourceRef → document materialization. When
    /// <paramref name="docFactory"/> is omitted the document is constructed via
    /// its public constructor: <paramref name="textField"/> receives the
    /// resolved content and fields are filled from the reference
    /// (<c>locator</c>, <c>source_id</c>, <c>title</c>, <c>query_id</c>, <c>score</c>,
    /// <c>metadata</c>, <paramref name="fieldMap"/> aliases).
    /// </summary>
    public static Port<TDoc> AddMaterializeDoc<TDoc>(
        this Flow flow,
        Port<SourceRef> source,
        Func<NodeContext, Artifact<SourceRef>, object?, TDoc>? docFactory = null,
        string textField = "text",
        IReadOnlyDictionary<string, string>? fieldMap = null,
        string relation = Relations.MaterializedFrom,
        bool refresh = true,
        Action<SourceRef, Exception?>? onError = null,
        string? provenance = null,
        string name = "materialize",
        bool capture = false,
        ExtractorIdentity? extractor = null,
        ICaptureStore? captureStore = null,
        Action<SourceCapture>? onCapture = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(textField);
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        var handle = flow.Node<TDoc>(
            name,
            async ctx =>
            {
                var refArtifact = ctx.Get<SourceRef>("ref_art");
                var reference = refArtifact.Data;
                var docId = $"resolved:{refArtifact.Id}";
                var captureId = $"capture:{docId}";
                if (!refresh && ctx.Context.Get(docId) is not null)
                {
                    return NodeOutput<TDoc>.None;
                }
                var retrieval = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["source_id"] = reference.SourceId,
                    ["locator"] = reference.Locator,
                };
                if (!string.IsNullOrEmpty(reference.Fragment))
                {
                    retrieval["fragment"] = reference.Fragment;
                }
                if (!string.IsNullOrEmpty(reference.QueryId))
                {
                    retrieval["query_id"] = reference.QueryId;
                }

                NodeOutput<TDoc> FailedCapture(ExtractorIdentity identity, string error)
                {
                    var failed = Capture.Build(
                        sourceId: reference.SourceId,
                        locator: reference.Locator,
                        fragment: reference.Fragment,
                        resolution: null,
                        extractor: identity,
                        status: CaptureStatus.Failed,
                        error: error,
                        retrieval: retrieval);
                    ctx.Changes.Create(failed, captureId);
                    ctx.Changes.Link(captureId, Relations.MaterializedFrom, refArtifact.Id);
                    onCapture?.Invoke(failed);
                    return NodeOutput<TDoc>.None;
                }

                var resolvedSource = ctx.Resources.GetSource(reference.SourceId);
                if (resolvedSource is null)
                {
                    onError?.Invoke(reference, null);
                    if (capture)
                    {
                        return FailedCapture(
                            extractor ?? new ExtractorIdentity
                            {
                                Id = "missing-source",
                                Version = Capture.PackageVersion(),
                            },
                            $"source '{reference.SourceId}' is not registered");
                    }
                    return NodeOutput<TDoc>.None;
                }
                object? content;
                ResolvedSource? resolution = null;
                try
                {
                    if (capture)
                    {
                        resolution = await resolvedSource.ResolveCapturedAsync(reference, ctx.CancellationToken)
                            .ConfigureAwait(false);
                        content = resolution.Content;
                    }
                    else
                    {
                        content = await resolvedSource.ResolveAsync(reference, ctx.CancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    onError?.Invoke(reference, ex);
                    if (capture)
                    {
                        return FailedCapture(
                            extractor ?? resolvedSource.CaptureIdentity(reference),
                            $"{ex.GetType().Name}: {ex.Message}");
                    }
                    return NodeOutput<TDoc>.None;
                }
                var document = docFactory is not null
                    ? docFactory(ctx, refArtifact, content)
                    : CreateDocument<TDoc>(reference, content, textField, fieldMap);
                if (document is null)
                {
                    return NodeOutput<TDoc>.None;
                }
                if (!capture)
                {
                    return NodeOutput.Create(document, docId, new ProvenanceLink(relation, refArtifact.Id));
                }
                var identity = extractor ?? resolvedSource.CaptureIdentity(reference);
                var rawArchived = false;
                if (captureStore is not null && resolution!.Raw is not null)
                {
                    await captureStore.PutAsync(resolution.Raw, ctx.CancellationToken).ConfigureAwait(false);
                    rawArchived = true;
                }
                var receipt = Capture.Build(
                    sourceId: reference.SourceId,
                    locator: reference.Locator,
                    fragment: reference.Fragment,
                    resolution: resolution,
                    extractor: identity,
                    retrieval: retrieval,
                    rawArchived: rawArchived);
                ctx.Changes.Create(receipt, captureId);
                ctx.Changes.Link(captureId, Relations.MaterializedFrom, refArtifact.Id);
                onCapture?.Invoke(receipt);
                return NodeOutput.Create(
                    document,
                    docId,
                    new ProvenanceLink(relation, refArtifact.Id),
                    new ProvenanceLink(Relations.ExtractedFrom, captureId));
            },
            Inputs.Of(("ref_art", source)),
            provenance: provenance);
        return handle.Created;
    }

    private static string DefaultQuery<TSource>(TSource data)
    {
        if (data is null)
        {
            return "";
        }
        if (data is string text)
        {
            return text;
        }
        var property = data.GetType().GetProperty("Text",
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        return property?.GetValue(data) as string ?? data.ToString() ?? "";
    }

    private static TDoc CreateDocument<TDoc>(
        SourceRef reference,
        object? content,
        string textField,
        IReadOnlyDictionary<string, string>? fieldMap)
    {
        var type = typeof(TDoc);
        if (type == typeof(string))
        {
            return (TDoc)(object)(Convert.ToString(content, System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }
        var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(ctor => ctor.GetParameters().Length)
            .ToArray();
        foreach (var constructor in constructors)
        {
            var parameters = constructor.GetParameters();
            var values = new object?[parameters.Length];
            var contentUsed = false;
            var ok = true;
            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                var name = Normalize(parameter.Name ?? "");
                if (Matches(name, textField) && TryConvert(content, parameter.ParameterType, out var textValue))
                {
                    values[index] = textValue;
                    contentUsed = true;
                    continue;
                }
                var mapped = fieldMap is not null
                    ? fieldMap.FirstOrDefault(pair => Normalize(pair.Key) == name).Value
                    : null;
                var field = Normalize(mapped ?? parameter.Name ?? "");
                if (TryRefValue(reference, field, parameter.ParameterType, out var refValue))
                {
                    values[index] = refValue;
                    continue;
                }
                if (parameter.HasDefaultValue)
                {
                    values[index] = parameter.DefaultValue;
                    continue;
                }
                if (!parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) is not null)
                {
                    values[index] = null;
                    continue;
                }
                ok = false;
                break;
            }
            if (!ok)
            {
                continue;
            }
            if (!contentUsed && parameters.Length == 1 && TryConvert(content, parameters[0].ParameterType, out var single))
            {
                values[0] = single;
                contentUsed = true;
            }
            if (!contentUsed && content is not null)
            {
                continue;
            }
            return (TDoc)constructor.Invoke(values);
        }
        throw new InvalidOperationException(
            $"type {type.Name} has no constructor accepting '{textField}' and reference fields; pass docFactory or use another textField");
    }

    private static bool TryRefValue(SourceRef reference, string field, Type targetType, out object? value)
    {
        object? raw;
        switch (field)
        {
            case "locator":
                raw = reference.Locator;
                break;
            case "sourceid":
                raw = reference.SourceId;
                break;
            case "fragment":
                raw = reference.Fragment;
                break;
            case "title":
                raw = reference.Title;
                break;
            case "excerpt":
                raw = reference.Excerpt;
                break;
            case "queryid":
                raw = reference.QueryId;
                break;
            case "score":
                raw = reference.Score;
                break;
            case "metadata":
                raw = reference.Metadata;
                break;
            case "sourceref":
            case "source_ref":
                raw = reference;
                break;
            default:
                value = null;
                return false;
        }
        if (raw is null)
        {
            if (!targetType.IsValueType || Nullable.GetUnderlyingType(targetType) is not null)
            {
                value = null;
                return true;
            }
            if (targetType == typeof(double))
            {
                value = 0.0;
                return true;
            }
            value = null;
            return false;
        }
        return TryConvert(raw, targetType, out value);
    }

    private static bool TryConvert(object? raw, Type targetType, out object? value)
    {
        if (raw is null)
        {
            value = targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null
                ? Activator.CreateInstance(targetType)
                : null;
            return true;
        }
        if (targetType.IsInstanceOfType(raw))
        {
            value = raw;
            return true;
        }
        var nullable = Nullable.GetUnderlyingType(targetType) ?? targetType;
        try
        {
            if (nullable == typeof(string))
            {
                value = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                return true;
            }
            if (nullable.IsEnum && raw is string text)
            {
                value = Enum.Parse(nullable, text, ignoreCase: true);
                return true;
            }
            value = Convert.ChangeType(raw, nullable, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            value = null;
            return false;
        }
    }

    private static bool Matches(string normalizedName, string configured) =>
        string.Equals(normalizedName, Normalize(configured), StringComparison.Ordinal);

    private static string Normalize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (ch != '_' && ch != '-')
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }
        return builder.ToString();
    }
}
