namespace Reactifact;

/// <summary>Well-known provenance relation names (module-level constants like Python).</summary>
public static class Relations
{
    /// <summary>The artifact is supported by the target artifact.</summary>
    public const string SupportedBy = "supported_by";

    /// <summary>The artifact was derived from the target artifact.</summary>
    public const string DerivedFrom = "derived_from";

    /// <summary>The artifact was extracted from the target artifact.</summary>
    public const string ExtractedFrom = "extracted_from";

    /// <summary>The artifact was materialized from the target artifact.</summary>
    public const string MaterializedFrom = "materialized_from";

    /// <summary>The artifact was resolved from the target artifact.</summary>
    public const string ResolvedFrom = "resolved_from";

    /// <summary>The artifact was calculated from the target artifact.</summary>
    public const string CalculatedFrom = "calculated_from";

    /// <summary>The artifact is refuted by the target artifact.</summary>
    public const string RefutedBy = "refuted_by";

    /// <summary>The artifact is contradicted by the target artifact.</summary>
    public const string ContradictedBy = "contradicted_by";

    /// <summary>All well-known relation names.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        SupportedBy, DerivedFrom, ExtractedFrom, MaterializedFrom,
        ResolvedFrom, CalculatedFrom, RefutedBy, ContradictedBy,
    ];

    /// <summary>Relations followed by default when walking provenance (all well-known names).</summary>
    public static IReadOnlyList<string> DefaultRelations => All;
}
