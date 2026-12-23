namespace Reactifact.Knowledge;

/// <summary>Character-budget chunker for unstructured sources.</summary>
public sealed class SizeChunker : IChunker
{
    /// <summary>Creates a size chunker.</summary>
    public SizeChunker(int maxChars = 2000, int overlapChars = 200)
    {
        if (maxChars < 1)
        {
            throw new ConfigException("maxChars must be >= 1");
        }
        MaxChars = maxChars;
        OverlapChars = Math.Min(Math.Max(0, overlapChars), maxChars / 2);
    }

    /// <summary>Maximum characters per chunk.</summary>
    public int MaxChars { get; }
    /// <summary>Overlap characters.</summary>
    public int OverlapChars { get; }
    /// <inheritdoc />
    public string Signature => $"size:{MaxChars}:{OverlapChars}";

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
            foreach (var part in ChunkSupport.SplitByChars(text, MaxChars, OverlapChars))
            {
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
