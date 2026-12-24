namespace Reactifact;

/// <summary>Identity and version of the code (or model) that produced an artifact.</summary>
public sealed record ExtractorIdentity
{
    /// <summary>Stable extractor id, for example the source or extractor type name.</summary>
    public string Id { get; init; } = "";

    /// <summary>How the extraction can be verified.</summary>
    public ExtractionKind Kind { get; init; } = ExtractionKind.Deterministic;

    /// <summary>Extractor code or parser version.</summary>
    public string Version { get; init; } = "";

    /// <summary>Optional digest of the extractor implementation.</summary>
    public string ImplementationSha256 { get; init; } = "";

    /// <summary>Optional digest of the extractor configuration.</summary>
    public string ConfigSha256 { get; init; } = "";

    /// <summary>Model id for model-based extraction.</summary>
    public string ModelId { get; init; } = "";

    /// <summary>Prompt hash for model-based extraction.</summary>
    public string PromptHash { get; init; } = "";
}
