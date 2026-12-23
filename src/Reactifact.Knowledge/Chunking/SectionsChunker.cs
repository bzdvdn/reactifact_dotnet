namespace Reactifact.Knowledge;

/// <summary>One chunk per section, splitting oversized sections and repeating the heading.</summary>
public sealed class SectionsChunker : IChunker
{
    /// <summary>Creates a sections chunker.</summary>
    public SectionsChunker(int maxTokens = 500, int overlap = 50)
    {
        if (maxTokens < 1)
        {
            throw new ConfigException("maxTokens must be >= 1");
        }
        MaxTokens = maxTokens;
        Overlap = Math.Min(Math.Max(0, overlap), maxTokens);
    }

    /// <summary>Token budget per chunk.</summary>
    public int MaxTokens { get; }
    /// <summary>Overlap tokens.</summary>
    public int Overlap { get; }
    /// <inheritdoc />
    public string Signature => $"sections:{MaxTokens}:{Overlap}";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Chunk>> ChunkAsync(Document document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var chunks = new List<Chunk>();
        for (var sectionIndex = 0; sectionIndex < document.Sections.Count; sectionIndex++)
        {
            var section = document.Sections[sectionIndex];
            var text = ChunkSupport.SectionText(document, section);
            var parts = ChunkSupport.SplitText(text, MaxTokens, Overlap);
            for (var index = 0; index < parts.Count; index++)
            {
                var part = parts[index];
                if (index > 0 && !string.IsNullOrEmpty(section.Heading) &&
                    !part.StartsWith($"# {section.Heading}", StringComparison.Ordinal))
                {
                    part = $"# {section.Heading}\n\n{part}";
                }
                chunks.Add(new Chunk
                {
                    Text = part,
                    SourceUri = document.Uri,
                    Metadata = ChunkSupport.Metadata(document, sectionIndex, section.Heading, chunks.Count),
                });
            }
        }
        return ValueTask.FromResult<IReadOnlyList<Chunk>>(chunks);
    }
}
