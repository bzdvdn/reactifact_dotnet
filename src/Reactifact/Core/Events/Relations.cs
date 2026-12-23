namespace Reactifact;

/// <summary>Well-known provenance relation names.</summary>
public static class Relations
{
    /// <summary>The artifact was derived from the target artifact.</summary>
    public const string DerivedFrom = "derived_from";

    /// <summary>The artifact is supported by the target artifact.</summary>
    public const string SupportedBy = "supported_by";

    /// <summary>The artifact was calculated from the target artifact.</summary>
    public const string CalculatedFrom = "calculated_from";

    /// <summary>The artifact was extracted from the target artifact.</summary>
    public const string ExtractedFrom = "extracted_from";

    /// <summary>The artifact was materialized from the target artifact.</summary>
    public const string MaterializedFrom = "materialized_from";
}
