using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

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

    public IReadOnlyList<Dictionary<string, object?>> Annotations(string traceId)
    {
        if (_review is not null)
        {
            return _review.Annotations(traceId).Select(item => (Item: item, Tag: DisplayTag(item.Tag)))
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

    public object ListTags()
    {
        if (_review is not null)
        {
            var visibleIds = AllTraces().Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in visibleIds)
            {
                foreach (var annotation in _review.Annotations(id))
                {
                    var display = DisplayTag(annotation.Tag);
                    if (display is not null)
                    {
                        counts[display] = counts.TryGetValue(display, out var count) ? count + 1 : 1;
                    }
                }
            }
            var reviewed = _review.ListTags()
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
        var items = TagVocabulary();
        return new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = items.Count,
        };
    }

    public IReadOnlyList<Dictionary<string, object?>> TagVocabulary()
    {
        lock (_gate)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var colors = new Dictionary<string, string>(StringComparer.Ordinal);
            var visible = AllTraces().Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var pair in _tagColors)
            {
                if (DisplayTag(pair.Key) is { } display)
                {
                    colors[display] = pair.Value;
                }
            }
            foreach (var pair in _annotations)
            {
                if (_deleted.Contains(pair.Key) || !visible.Contains(pair.Key))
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

    public int TagRuns(IEnumerable<string> ids, string tag, string note = "", string color = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var traceIds = ids.Where(id => Find(id) is not null).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return _review.TagRuns(traceIds, scopedTag, note, color);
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

    public int UntagRuns(IEnumerable<string> ids, string tag)
    {
        var traceIds = ids.Where(id => Find(id) is not null).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return _review.UntagRuns(traceIds, scopedTag);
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

    public bool SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            _review.SetTagColor(scopedName, color);
            return true;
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
            return true;
        }
    }

    public bool RenameTag(string oldName, string newName, string? color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var scopedOld = ScopedTag(oldName);
        var scopedNew = ScopedTag(newName);
        if (_review is not null)
        {
            _review.RenameTag(scopedOld, scopedNew, color);
            return true;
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
            return true;
        }
    }

    public bool DeleteTag(string name)
    {
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            _review.DeleteTag(scopedName);
            return true;
        }
        lock (_gate)
        {
            _tagColors.Remove(scopedName);
            foreach (var list in _annotations.Values)
            {
                list.RemoveAll(item =>
                    string.Equals(item["tag"]?.ToString(), scopedName, StringComparison.Ordinal));
            }
            return true;
        }
    }

    public bool DeleteTrace(string id)
    {
        if (Find(id) is null)
        {
            return false;
        }
        lock (_gate)
        {
            _deleted.Add(id);
        }
        return true;
    }

    public int DeleteSession(string sessionId)
    {
        var ids = AllTraces().Where(trace =>
            string.Equals(trace.SessionId, sessionId, StringComparison.Ordinal)).Select(trace => trace.Id).ToArray();
        lock (_gate)
        {
            foreach (var id in ids)
            {
                _deleted.Add(id);
            }
        }
        return ids.Length;
    }
}
