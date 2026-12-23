using System.Security.Cryptography;
using System.Text;

namespace Reactifact;

/// <summary>A reference to an external object (search result or resolvable document).</summary>
public sealed record SourceRef
{
    /// <summary>Id of the configured source that produced this reference.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Source-specific locator (path, URL, id).</summary>
    public string Locator { get; init; } = "";
    /// <summary>Optional fragment inside the locator (chunk/section id).</summary>
    public string Fragment { get; init; } = "";
    /// <summary>Arbitrary JSON-safe metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();
    /// <summary>Relevance score, when this ref came from search.</summary>
    public double? Score { get; init; }
    /// <summary>Display title.</summary>
    public string Title { get; init; } = "";
    /// <summary>Short excerpt shown to the model.</summary>
    public string Excerpt { get; init; } = "";
    /// <summary>Owner query id for provenance/scoping.</summary>
    public string QueryId { get; init; } = "";

    /// <summary>Stable id of the referenced object (source + locator + optional fragment).</summary>
    public string StableId()
    {
        var raw = $"{SourceId}:{Locator}";
        if (!string.IsNullOrEmpty(Fragment))
        {
            raw = $"{raw}#{Fragment}";
        }
        return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
