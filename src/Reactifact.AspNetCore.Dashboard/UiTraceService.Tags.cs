using System.Text;

namespace Reactifact.AspNetCore;

internal sealed partial class UiTraceService
{
    private static string? OwnerTagPrefix()
    {
        var owner = TraceAccessScope.OwnerId;
        if (string.IsNullOrWhiteSpace(owner))
        {
            return null;
        }
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(owner))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"__owner:{token}::";
    }

    private static string ScopedTag(string tag) => OwnerTagPrefix() is { } prefix ? prefix + tag : tag;

    private static string? DisplayTag(string stored)
    {
        var prefix = OwnerTagPrefix();
        if (prefix is null)
        {
            return stored;
        }
        return stored.StartsWith(prefix, StringComparison.Ordinal) ? stored[prefix.Length..] : null;
    }

    public async Task<IReadOnlyList<Dictionary<string, object?>>> AnnotationsAsync(
        string traceId,
        CancellationToken cancellationToken = default)
    {
        if (_review is not null)
        {
            var stored = await _review.AnnotationsAsync(traceId, cancellationToken).ConfigureAwait(false);
            return stored.Select(item => (Item: item, Tag: DisplayTag(item.Tag)))
                .Where(pair => pair.Tag is not null)
                .Select(pair => new Dictionary<string, object?>
                {
                    ["tag"] = pair.Tag,
                    ["note"] = pair.Item.Note,
                    ["color"] = pair.Item.Color,
                    ["created_at"] = pair.Item.CreatedAt,
                    ["updated_at"] = pair.Item.UpdatedAt,
                }).ToArray();
        }
        lock (_gate)
        {
            if (!_annotations.TryGetValue(traceId, out var list))
            {
                return [];
            }
            var result = new List<Dictionary<string, object?>>();
            foreach (var item in list)
            {
                var tag = DisplayTag(UiTraceProjection.Text(item["tag"]));
                if (tag is null)
                {
                    continue;
                }
                var copy = new Dictionary<string, object?>(item) { ["tag"] = tag };
                result.Add(copy);
            }
            return result;
        }
    }

    public async Task<object> ListTagsAsync(CancellationToken cancellationToken = default)
    {
        if (_review is not null)
        {
            var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
            var visibleIds = all.Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in visibleIds)
            {
                var stored = await _review.AnnotationsAsync(id, cancellationToken).ConfigureAwait(false);
                foreach (var annotation in stored)
                {
                    var display = DisplayTag(annotation.Tag);
                    if (display is not null)
                    {
                        counts[display] = counts.TryGetValue(display, out var count) ? count + 1 : 1;
                    }
                }
            }
            var tags = await _review.ListTagsAsync(cancellationToken).ConfigureAwait(false);
            var reviewed = tags
                .Select(item => (Item: item, Display: DisplayTag(item.Name)))
                .Where(pair => pair.Display is not null && counts.ContainsKey(pair.Display))
                .Select(pair => new Dictionary<string, object?>
                {
                    ["name"] = pair.Display,
                    ["color"] = pair.Item.Color,
                    ["count"] = counts[pair.Display!],
                    ["created_at"] = pair.Item.CreatedAt,
                }).ToArray();
            return new Dictionary<string, object?>
            {
                ["items"] = reviewed,
                ["total"] = reviewed.Length,
            };
        }
        var items = await TagVocabularyAsync(cancellationToken).ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = items.Count,
        };
    }

    public async Task<IReadOnlyList<Dictionary<string, object?>>> TagVocabularyAsync(
        CancellationToken cancellationToken = default)
    {
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var visible = all.Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
        lock (_gate)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var colors = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in _tagColors)
            {
                if (DisplayTag(pair.Key) is { } display)
                {
                    colors[display] = pair.Value;
                }
            }
            foreach (var pair in _annotations)
            {
                if (_deleted.ContainsKey(pair.Key) || !visible.Contains(pair.Key))
                {
                    continue;
                }
                foreach (var annotation in pair.Value)
                {
                    var name = DisplayTag(UiTraceProjection.Text(annotation["tag"]));
                    if (name is not null)
                    {
                        counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;
                    }
                }
            }
            var names = colors.Keys.Concat(counts.Keys).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal);
            return names.Select(name => new Dictionary<string, object?>
            {
                ["name"] = name,
                ["color"] = colors.TryGetValue(name, out var color) ? color : "",
                ["count"] = counts.TryGetValue(name, out var count) ? count : 0,
            }).ToArray();
        }
    }

    public async Task<int> TagRunsAsync(
        IEnumerable<string> ids,
        string tag,
        string note = "",
        string color = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var visible = all.Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
        var traceIds = ids.Where(visible.Contains).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return await _review.TagRunsAsync(traceIds, scopedTag, note, color, cancellationToken)
                .ConfigureAwait(false);
        }
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(color) || !_tagColors.ContainsKey(scopedTag))
            {
                _tagColors[scopedTag] = color;
            }
            var effectiveColor = _tagColors[scopedTag];
            var now = DateTimeOffset.UtcNow;
            foreach (var traceId in traceIds)
            {
                if (!_annotations.TryGetValue(traceId, out var list))
                {
                    list = [];
                    _annotations[traceId] = list;
                }
                var existing = list.FirstOrDefault(item =>
                    string.Equals(item["tag"]?.ToString(), scopedTag, StringComparison.Ordinal));
                if (existing is null)
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["tag"] = scopedTag,
                        ["note"] = note,
                        ["color"] = effectiveColor,
                        ["created_at"] = now,
                        ["updated_at"] = now,
                    });
                }
                else
                {
                    existing["note"] = note;
                    existing["color"] = effectiveColor;
                    existing["updated_at"] = now;
                }
            }
            return traceIds.Length;
        }
    }

    public async Task<int> UntagRunsAsync(
        IEnumerable<string> ids,
        string tag,
        CancellationToken cancellationToken = default)
    {
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var visible = all.Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
        var traceIds = ids.Where(visible.Contains).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return await _review.UntagRunsAsync(traceIds, scopedTag, cancellationToken).ConfigureAwait(false);
        }
        lock (_gate)
        {
            var removed = 0;
            foreach (var traceId in traceIds)
            {
                if (_annotations.TryGetValue(traceId, out var list))
                {
                    removed += list.RemoveAll(item =>
                        string.Equals(item["tag"]?.ToString(), scopedTag, StringComparison.Ordinal));
                }
            }
            return removed;
        }
    }

    public async Task SetTagColorAsync(
        string name,
        string color,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            await _review.SetTagColorAsync(scopedName, color, cancellationToken).ConfigureAwait(false);
            return;
        }
        lock (_gate)
        {
            _tagColors[scopedName] = color;
            foreach (var list in _annotations.Values)
            {
                foreach (var item in list.Where(item =>
                             string.Equals(item["tag"]?.ToString(), scopedName, StringComparison.Ordinal)))
                {
                    item["color"] = color;
                }
            }
        }
    }

    public async Task RenameTagAsync(
        string oldName,
        string newName,
        string? color,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var scopedOld = ScopedTag(oldName);
        var scopedNew = ScopedTag(newName);
        if (_review is not null)
        {
            await _review.RenameTagAsync(scopedOld, scopedNew, color, cancellationToken).ConfigureAwait(false);
            return;
        }
        lock (_gate)
        {
            if (_tagColors.TryGetValue(scopedOld, out var oldColor) || color is not null)
            {
                _tagColors.Remove(scopedOld);
                _tagColors[scopedNew] = color ?? oldColor ?? "";
            }
            foreach (var list in _annotations.Values)
            {
                foreach (var item in list.Where(item =>
                             string.Equals(item["tag"]?.ToString(), scopedOld, StringComparison.Ordinal)))
                {
                    item["tag"] = scopedNew;
                    if (color is not null)
                    {
                        item["color"] = color;
                    }
                    item["updated_at"] = DateTimeOffset.UtcNow;
                }
            }
        }
    }

    public async Task DeleteTagAsync(string name, CancellationToken cancellationToken = default)
    {
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            await _review.DeleteTagAsync(scopedName, cancellationToken).ConfigureAwait(false);
            return;
        }
        lock (_gate)
        {
            _tagColors.Remove(scopedName);
            foreach (var list in _annotations.Values)
            {
                list.RemoveAll(item =>
                    string.Equals(item["tag"]?.ToString(), scopedName, StringComparison.Ordinal));
            }
        }
    }

    public async Task<bool> DeleteTraceAsync(string id, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return false;
        }
        if (_deletion is not null)
        {
            return await _deletion.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        }
        _deleted[id] = 0;
        return true;
    }

    public async Task<int> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var ids = all.Where(trace =>
                string.Equals(trace.SessionId, sessionId, StringComparison.Ordinal))
            .Select(trace => trace.Id)
            .ToArray();
        var deleted = 0;
        foreach (var id in ids)
        {
            if (_deletion is not null)
            {
                if (await _deletion.DeleteAsync(id, cancellationToken).ConfigureAwait(false))
                {
                    deleted++;
                }
            }
            else
            {
                _deleted[id] = 0;
                deleted++;
            }
        }
        return deleted;
    }
}
