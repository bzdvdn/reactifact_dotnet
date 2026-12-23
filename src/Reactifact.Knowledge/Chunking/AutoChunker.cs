namespace Reactifact.Knowledge;

/// <summary>Paragraph-aware token-budget chunking (tokens approximated as len/4).</summary>
public sealed class AutoChunker : IChunker
{
    /// <summary>Creates an auto chunker.</summary>
    public AutoChunker(int maxTokens = 500, int overlap = 50)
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
    /// <summary>Overlap tokens carried to the next chunk.</summary>
    public int Overlap { get; }
    /// <inheritdoc />
    public string Signature => $"auto:{MaxTokens}:{Overlap}";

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
            foreach (var part in ChunkSupport.SplitText(text, MaxTokens, Overlap))
            {
                if (string.IsNullOrWhiteSpace(part))
                {
                    continue;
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
