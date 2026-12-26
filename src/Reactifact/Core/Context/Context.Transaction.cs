namespace Reactifact;

public sealed partial class Context
{
    /// <summary>
    /// Lazily indexed read → write dependencies, built incrementally as commits
    /// are appended instead of scanning the whole commit history on every patch.
    /// </summary>
    private sealed class StaleIndex
    {
        private readonly Dictionary<string, List<string>> _dependents = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);

        public void Add(Commit commit)
        {
            foreach (var read in commit.Reads)
            {
                foreach (var write in commit.Writes)
                {
                    if (write != read)
                    {
                        Add(read, write);
                    }
                }
            }
        }

        private void Add(string read, string dependent)
        {
            if (!_dependents.TryGetValue(read, out var list))
            {
                list = [];
                _dependents[read] = list;
                _seen[read] = new HashSet<string>(StringComparer.Ordinal);
            }
            if (_seen[read].Add(dependent))
            {
                list.Add(dependent);
            }
        }

        public IReadOnlyList<string> For(string artifactId) =>
            _dependents.TryGetValue(artifactId, out var found) ? found : [];

        public StaleIndex Clone()
        {
            var copy = new StaleIndex();
            foreach (var pair in _dependents)
            {
                copy._dependents[pair.Key] = new List<string>(pair.Value);
                copy._seen[pair.Key] = new HashSet<string>(_seen[pair.Key], StringComparer.Ordinal);
            }
            return copy;
        }
    }

    /// <summary>
    /// Copy-on-write overlay for a single <see cref="ApplyPatch"/> or an atomic
    /// batch (<see cref="ApplyPatches"/>) followed by <see cref="Commit"/>.
    /// It only records touched artifacts, version lists, relations and events,
    /// so applying a patch costs O(touched) instead of cloning the whole context.
    /// If validation throws before <see cref="Commit"/>, the owner is untouched.
    /// </summary>
    private sealed class PatchTransaction(Context owner)
    {
        private readonly Context _owner = owner;
        private readonly Dictionary<string, IArtifact?> _artifacts = new(StringComparer.Ordinal);
        private readonly List<(bool Add, string Id)> _orderOps = [];
        private readonly Dictionary<string, List<ArtifactVersion>> _versions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IArtifact?> _deletedSnapshots = new(StringComparer.Ordinal);
        private readonly List<Relation> _links = [];
        private readonly HashSet<Relation> _linkSet = [];
        private readonly HashSet<Relation> _unlinked = [];
        private readonly StaleIndex _staleDependents = new();
        private readonly List<Commit> _commits = [];
        private readonly List<ArtifactEvent> _events = [];

        public bool HasChanges => _commits.Count > 0;

        public int Version => _owner._version + _commits.Count;

        public string? HeadId => _commits.Count > 0 ? _commits[^1].Id : _owner.HeadId;

        public bool TryGetArtifact(string id, out IArtifact artifact)
        {
            if (_artifacts.TryGetValue(id, out var changed))
            {
                if (changed is null)
                {
                    artifact = null!;
                    return false;
                }
                artifact = changed;
                return true;
            }
            if (_owner._artifacts.TryGetValue(id, out var existing))
            {
                artifact = existing;
                return true;
            }
            artifact = null!;
            return false;
        }

        public void PutArtifact(string id, IArtifact artifact) => _artifacts[id] = artifact;

        public void DeleteArtifact(string id) => _artifacts[id] = null;

        public void OrderAdd(string id) => _orderOps.Add((true, id));

        public void OrderRemove(string id) => _orderOps.Add((false, id));

        public List<ArtifactVersion> EditableVersions(string artifactId)
        {
            if (!_versions.TryGetValue(artifactId, out var list))
            {
                list = _owner._versions.TryGetValue(artifactId, out var existing) ? [.. existing] : [];
                _versions[artifactId] = list;
            }
            return list;
        }

        public void SetDeletedSnapshot(string id, IArtifact snapshot) => _deletedSnapshots[id] = snapshot;

        public void ClearDeletedSnapshot(string id) => _deletedSnapshots[id] = null;

        public bool HasRelation(Relation relation)
        {
            if (_linkSet.Contains(relation))
            {
                return true;
            }
            if (_unlinked.Contains(relation))
            {
                return false;
            }
            return _owner._relationSet.Contains(relation);
        }

        public void AddLink(Relation relation)
        {
            _unlinked.Remove(relation);
            if (_linkSet.Add(relation))
            {
                _links.Add(relation);
            }
        }

        public int Unlink(string sourceId, string? relation, string? targetId)
        {
            var removed = 0;
            for (var i = _links.Count - 1; i >= 0; i--)
            {
                var edge = _links[i];
                if (!Matches(edge))
                {
                    continue;
                }
                _links.RemoveAt(i);
                _linkSet.Remove(edge);
                removed++;
                if (_owner._relationSet.Contains(edge))
                {
                    _unlinked.Add(edge);
                }
            }
            foreach (var edge in _owner._relations)
            {
                if (!Matches(edge) || _unlinked.Contains(edge) || _linkSet.Contains(edge))
                {
                    continue;
                }
                _unlinked.Add(edge);
                removed++;
            }
            return removed;

            bool Matches(Relation edge) =>
                edge.SourceId == sourceId &&
                (relation is null || edge.RelationName == relation) &&
                (targetId is null || edge.TargetId == targetId);
        }

        public IReadOnlyList<string> StaleDependentsFor(string artifactId) => _staleDependents.For(artifactId);

        public void Stage(Commit commit, List<ArtifactEvent> events)
        {
            _commits.Add(commit);
            _events.AddRange(events);
            _staleDependents.Add(commit);
        }

        /// <summary>Flushes the staged overlay into the owner. Cannot throw on valid staged data.</summary>
        public void Commit()
        {
            foreach (var pair in _artifacts)
            {
                if (pair.Value is null)
                {
                    _owner._artifacts.Remove(pair.Key);
                }
                else
                {
                    _owner._artifacts[pair.Key] = pair.Value;
                }
            }
            foreach (var (add, id) in _orderOps)
            {
                if (add)
                {
                    _owner.AppendOrder(id);
                }
                else
                {
                    _owner.RemoveOrder(id);
                }
            }
            foreach (var pair in _versions)
            {
                _owner._versions[pair.Key] = pair.Value;
            }
            foreach (var pair in _deletedSnapshots)
            {
                if (pair.Value is null)
                {
                    _owner._deletedSnapshots.Remove(pair.Key);
                }
                else
                {
                    _owner._deletedSnapshots[pair.Key] = pair.Value;
                }
            }
            if (_unlinked.Count > 0)
            {
                _owner._relations.RemoveAll(_unlinked.Contains);
                _owner._relationSet.RemoveWhere(_unlinked.Contains);
            }
            foreach (var edge in _links)
            {
                if (_owner._relationSet.Add(edge))
                {
                    _owner._relations.Add(edge);
                }
            }
            if (_unlinked.Count > 0 || _links.Count > 0)
            {
                _owner._relationsBySource = null;
            }
            _owner._events.AddRange(_events);
            foreach (var commit in _commits)
            {
                _owner._commits.Add(commit);
                _owner._staleDependents.Add(commit);
            }
            _owner._version += _commits.Count;
            _owner.InvalidateTypeIndex();
        }
    }
}
