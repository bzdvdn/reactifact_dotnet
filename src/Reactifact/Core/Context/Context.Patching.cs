using System.Reflection;

namespace Reactifact;

public sealed partial class Context
{
    /// <summary>
    /// Applies all operations of a patch atomically and records one commit.
    /// Returns the commit, or null when every operation was a no-op.
    /// </summary>
    /// <exception cref="ArtifactConflict">An expected version did not match.</exception>
    /// <exception cref="ArtifactTypeMismatch">An id was reused with another payload type.</exception>
    /// <exception cref="KeyNotFoundException">An update targets a missing artifact.</exception>
    public Commit? ApplyPatch(Patch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        EnsureMutable();
        var transaction = new PatchTransaction(this);
        var commit = ApplyPatchCore(patch, transaction);
        if (commit is null)
        {
            return null;
        }
        transaction.Commit();
        return commit;
    }

    private Commit? ApplyPatchCore(Patch patch, PatchTransaction tx)
    {
        var stagedEvents = new List<ArtifactEvent>();
        var writes = new List<string>();
        var writeSet = new HashSet<string>(StringComparer.Ordinal);
        var summary = new List<CommitOperation>();
        var now = _time.GetUtcNow();
        var recordedVersions = new List<(string Id, int Index)>();

        void RecordVersion(ArtifactVersion version)
        {
            var list = tx.EditableVersions(version.ArtifactId);
            recordedVersions.Add((version.ArtifactId, list.Count));
            list.Add(version);
        }

        void RecordWrite(string id)
        {
            if (writeSet.Add(id))
            {
                writes.Add(id);
            }
        }

        void EmitStaleFor(string id)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependent in _staleDependents.For(id))
            {
                EmitStale(dependent, seen);
            }
            foreach (var dependent in tx.StaleDependentsFor(id))
            {
                EmitStale(dependent, seen);
            }
        }

        void EmitStale(string dependent, HashSet<string> seen)
        {
            if (!tx.TryGetArtifact(dependent, out var artifact) || !seen.Add(dependent))
            {
                return;
            }
            stagedEvents.Add(new ArtifactEvent(EventType.ArtifactStale, artifact.DataType, dependent));
        }

        foreach (var operation in patch.Operations)
        {
            switch (operation)
            {
                case CreateOperation create:
                    {
                        var dataType = create.Data.GetType();
                        var hash = Hashing.ContentHash(create.Data);
                        if (tx.TryGetArtifact(create.Id, out var existing))
                        {
                            if (existing.DataType != dataType)
                            {
                                throw new ArtifactTypeMismatch(create.Id, existing.DataType, dataType);
                            }
                            if (existing.ContentHash == hash)
                            {
                                continue; // identical refresh is a no-op
                            }
                            var version = existing.Version + 1;
                            var refreshed = ArtifactFactory.Create(
                                dataType, create.Id, create.Data, version, hash, now, patch.Author);
                            tx.PutArtifact(create.Id, refreshed);
                            RecordVersion(new ArtifactVersion(create.Id, version, dataType, create.Data, hash, null, now));
                            stagedEvents.Add(new ArtifactEvent(EventType.ArtifactUpdated, dataType, create.Id));
                            EmitStaleFor(create.Id);
                            RecordWrite(create.Id);
                            summary.Add(new CommitOperation("refresh", create.Id, ArtifactTypes.IdOf(dataType), hash));
                        }
                        else
                        {
                            var created = ArtifactFactory.Create(
                                dataType, create.Id, create.Data, 1, hash, now, patch.Author);
                            tx.PutArtifact(create.Id, created);
                            tx.OrderAdd(create.Id);
                            tx.ClearDeletedSnapshot(create.Id);
                            RecordVersion(new ArtifactVersion(create.Id, 1, dataType, create.Data, hash, null, now));
                            stagedEvents.Add(new ArtifactEvent(EventType.ArtifactCreated, dataType, create.Id));
                            RecordWrite(create.Id);
                            summary.Add(new CommitOperation("create", create.Id, ArtifactTypes.IdOf(dataType), hash));
                        }
                        break;
                    }
                case UpdateOperation update:
                    {
                        if (!tx.TryGetArtifact(update.Id, out var existing))
                        {
                            throw new KeyNotFoundException($"cannot update missing artifact '{update.Id}'");
                        }
                        var dataType = update.Data.GetType();
                        if (existing.DataType != dataType)
                        {
                            throw new ArtifactTypeMismatch(update.Id, existing.DataType, dataType);
                        }
                        if (update.ExpectedVersion is not null && existing.Version != update.ExpectedVersion)
                        {
                            throw new ArtifactConflict(update.Id, update.ExpectedVersion.Value, existing.Version);
                        }
                        var hash = Hashing.ContentHash(update.Data);
                        if (hash == existing.ContentHash)
                        {
                            continue;
                        }
                        var version = existing.Version + 1;
                        var refreshed = ArtifactFactory.Create(
                            dataType, update.Id, update.Data, version, hash, now, patch.Author);
                        tx.PutArtifact(update.Id, refreshed);
                        RecordVersion(new ArtifactVersion(update.Id, version, dataType, update.Data, hash, null, now));
                        stagedEvents.Add(new ArtifactEvent(EventType.ArtifactUpdated, dataType, update.Id));
                        EmitStaleFor(update.Id);
                        RecordWrite(update.Id);
                        summary.Add(new CommitOperation("update", update.Id, ArtifactTypes.IdOf(dataType), hash));
                        break;
                    }
                case DeleteOperation delete:
                    {
                        if (!tx.TryGetArtifact(delete.Id, out var existing))
                        {
                            continue;
                        }
                        tx.DeleteArtifact(delete.Id);
                        tx.OrderRemove(delete.Id);
                        tx.SetDeletedSnapshot(delete.Id, existing);
                        stagedEvents.Add(new ArtifactEvent(EventType.ArtifactDeleted, existing.DataType, delete.Id));
                        EmitStaleFor(delete.Id);
                        RecordWrite(delete.Id);
                        summary.Add(new CommitOperation("delete", delete.Id, ArtifactTypes.IdOf(existing.DataType),
                            existing.ContentHash));
                        break;
                    }
                case LinkOperation link:
                    {
                        var relation = new Relation(link.SourceId, link.Relation, link.TargetId);
                        if (tx.HasRelation(relation))
                        {
                            continue;
                        }
                        tx.AddLink(relation);
                        summary.Add(new CommitOperation("link", link.SourceId, Relation: link.Relation,
                            TargetId: link.TargetId));
                        break;
                    }
                case UnlinkOperation unlink:
                    {
                        var removed = tx.Unlink(unlink.SourceId, unlink.Relation, unlink.TargetId);
                        if (removed > 0)
                        {
                            summary.Add(new CommitOperation("unlink", unlink.SourceId, Relation: unlink.Relation,
                                TargetId: unlink.TargetId));
                        }
                        break;
                    }
            }
        }

        if (summary.Count == 0)
        {
            return null;
        }

        var versionNumber = tx.Version + 1;
        var parent = tx.HeadId;
        var reads = patch.Reads.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var descriptor = new Dictionary<string, object?>
        {
            ["parent"] = parent,
            ["version"] = versionNumber,
            ["author"] = patch.Author,
            ["reads"] = reads,
            ["writes"] = writes.ToArray(),
            ["operations"] = summary.Select(o => new Dictionary<string, object?>
            {
                ["kind"] = o.Kind,
                ["id"] = o.ArtifactId,
                ["type"] = o.TypeId,
                ["sha256"] = o.ContentHash,
                ["relation"] = o.Relation,
                ["target"] = o.TargetId,
            }).ToArray(),
        };
        var commitId = "c:" + Hashing.ShortHash(descriptor, 16);
        foreach (var (id, index) in recordedVersions)
        {
            var list = tx.EditableVersions(id);
            list[index] = list[index] with { CommitId = commitId };
        }

        var commit = new Commit(commitId, parent, versionNumber, patch.Author, reads, writes, summary, now);
        tx.Stage(commit, stagedEvents);
        return commit;
    }

    /// <summary>
    /// Applies a generation of patches atomically: either every non-null patch
    /// commits or the context stays untouched. Returns commits aligned with the
    /// input patches (null for skipped/no-op entries).
    /// </summary>
    internal Commit?[] ApplyPatches(IReadOnlyList<Patch?> patches)
    {
        EnsureMutable();
        if (patches.Count == 0)
        {
            return [];
        }
        var transaction = new PatchTransaction(this);
        var results = new Commit?[patches.Count];
        for (var i = 0; i < patches.Count; i++)
        {
            if (patches[i] is { Operations.Count: > 0 } patch)
            {
                results[i] = ApplyPatchCore(patch, transaction);
            }
        }
        if (transaction.HasChanges)
        {
            transaction.Commit();
        }
        return results;
    }

    private void EmitStaleEvents(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependent in StaleDependents(id))
        {
            if (!_artifacts.TryGetValue(dependent, out var artifact))
            {
                continue;
            }
            if (seen.Add(dependent))
            {
                _events.Add(new ArtifactEvent(EventType.ArtifactStale, artifact.DataType, dependent));
            }
        }
    }

}
