namespace Reactifact.Knowledge;

/// <summary>Turns a raw document into a canonical document.</summary>
public interface IExtractor
{
    /// <summary>Extracts heading-anchored sections from a raw document.</summary>
    ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default);
}
