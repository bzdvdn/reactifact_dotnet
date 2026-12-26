using System.Globalization;
using System.Text.Json;

namespace Reactifact.Support;

/// <summary>Decision-hash and TTL validation for human approvals (HITL).</summary>
internal static class SupportApproval
{
    public static (ApprovalState? State, string Problem, string VerifiedCanonicalization) Check(
        Artifact<PendingQuestion> question,
        Artifact<Decision> decision,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(decision);
        var data = question.Data;
        if (data.Status != QuestionStatus.Answered)
        {
            return (ApprovalState.Stale, "the approval question is no longer available", "");
        }
        var notes = data.Notes;
        var decisionId = notes is null ? "" : ReadNote(notes, "decision_id");
        if (string.IsNullOrEmpty(decisionId))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its decision binding; please re-ask or drain it", "");
        }
        if (!string.Equals(decisionId, decision.Id, StringComparison.Ordinal))
        {
            return (ApprovalState.Stale, "this approval was issued for a different decision", "");
        }
        var recordedHash = notes is null ? "" : ReadNote(notes, "decision_hash");
        if (string.IsNullOrEmpty(recordedHash))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its decision hash; please re-ask or drain it", "");
        }
        var algorithm = ReadNote(notes!, "decision_hash_algorithm");
        var canonicalization = ReadNote(notes!, "decision_hash_canonicalization");
        if (string.IsNullOrEmpty(algorithm))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its hash algorithm; please re-ask or drain it", "");
        }
        if (!string.Equals(algorithm, Audit.HashAlgorithm, StringComparison.Ordinal))
        {
            return (ApprovalState.Unverifiable,
                "the approval was bound to a different hash algorithm; please re-ask or drain it", "");
        }
        if (string.IsNullOrEmpty(canonicalization))
        {
            return (ApprovalState.Unverifiable,
                "the approval is missing its hash canonicalization; please re-ask or drain it", "");
        }
        string expectedHash;
        try
        {
            expectedHash = Audit.DataHash(decision.Data, canonicalization);
        }
        catch (ArgumentException)
        {
            return (ApprovalState.Unverifiable,
                "the approval was bound to an unsupported hash canonicalization; please re-ask or drain it", "");
        }
        if (!string.Equals(recordedHash, expectedHash, StringComparison.Ordinal))
        {
            return (ApprovalState.Stale,
                "the refund decision changed while waiting for approval; please confirm the updated amount",
                canonicalization);
        }
        var ttl = ReadDouble(notes!, "ttl_seconds");
        if (ttl is > 0)
        {
            var requestedAt = ReadRequestedAt(notes!) ?? question.CreatedAt;
            var current = now ?? DateTimeOffset.UtcNow;
            if ((current - requestedAt).TotalSeconds > ttl.Value)
            {
                return (ApprovalState.Expired,
                    "the approval request expired; please start a new refund request",
                    canonicalization);
            }
        }
        return (null, "", canonicalization);
    }

    public static string QuestionIdOf(string answerArtifactId)
    {
        var prefix = ArtifactTypes.PrefixOf(typeof(ApprovalDecision)) + ":";
        return answerArtifactId.StartsWith(prefix, StringComparison.Ordinal)
            ? answerArtifactId[prefix.Length..]
            : "";
    }

    private static string ReadNote(IReadOnlyDictionary<string, object?> notes, string key) =>
        notes.TryGetValue(key, out var raw) ? raw switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? "",
            JsonElement element => element.ToString(),
            _ => raw?.ToString() ?? "",
        } : "";

    private static double? ReadDouble(IReadOnlyDictionary<string, object?> notes, string key)
    {
        if (!notes.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }
        return raw switch
        {
            int value => value,
            long value => value,
            double value => value,
            float value => value,
            decimal value => (double)value,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetDouble(out var parsed) => parsed,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static DateTimeOffset? ReadRequestedAt(IReadOnlyDictionary<string, object?> notes)
    {
        var millis = ReadDouble(notes, "requested_at");
        return millis is null
            ? null
            : DateTimeOffset.FromUnixTimeMilliseconds((long)millis.Value);
    }
}
