using Reactifact.AI;
using Reactifact.Knowledge;
using Reactifact.Logging;

namespace Reactifact.KnowledgeBase;

/// <summary>Build and query a real knowledge base without an external vector service.</summary>
public static class KnowledgeBaseApp
{
    /// <summary>Runs the CLI command.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal))
        {
            await output.WriteLineAsync(Usage()).ConfigureAwait(false);
            return 0;
        }
        try
        {
            var options = Options.Parse(args);
            using var logging = ReactifactLogging.ConfigureFromEnvironment();
            var docs = Path.GetFullPath(options.Docs);
            var db = Path.GetFullPath(options.Db);
            Directory.CreateDirectory(Path.GetDirectoryName(db)!);
            var index = new SqliteIndex(db);
            var embeddingSpec = EmbeddingSpec.DetectEnvironment();
            var provider = embeddingSpec?.Build(onError: reason =>
                Console.Error.WriteLine($"embedding unavailable ({reason}); using HashEmbedder"));
            IKnowledgeEmbedder embedder = provider is null
                ? new HashEmbedder(256)
                : new CachingEmbedder(
                    new ProviderEmbedder(provider),
                    new FileEmbeddingCache(Path.GetFullPath(options.Cache)));
            var pipeline = new KnowledgePipeline(
                new FilesystemConnector(docs, sourceId: "docs"),
                embedder,
                chunker: new SectionsChunker(options.MaxTokens, 60),
                index: index);
            IDocStore store = options.Store == "sqlite"
                ? new SqliteDocStore(Path.GetFullPath(options.State ?? ".reactifact/knowledge/state.sqlite3"))
                : new JsonDocStore(Path.GetFullPath(options.State ?? JsonDocStore.DefaultPath()));
            var report = await pipeline.RunAsync(docStore: store).ConfigureAwait(false);
            await output.WriteLineAsync(
                $"{report.SourceId}: {report.DocumentsIngested} documents, {report.ChunksIndexed} chunks indexed")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                $"  incremental: {report.DocumentsChanged} changed, {report.DocumentsSkipped} skipped, " +
                $"{report.DocumentsDeleted} deleted").ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(options.Query))
            {
                var hits = await pipeline.QueryAsync(options.Query, topK: options.TopK, hybrid: true)
                    .ConfigureAwait(false);
                await output.WriteLineAsync($"\nquery: {options.Query}").ConfigureAwait(false);
                var rank = 1;
                foreach (var hit in hits)
                {
                    var firstLine = hit.Text.Trim().Split('\n')[0];
                    if (firstLine.Length > 120)
                    {
                        firstLine = firstLine[..120];
                    }
                    await output.WriteLineAsync($"  [{rank}] {hit.SourceUri} (score={hit.Score:F4})").ConfigureAwait(false);
                    await output.WriteLineAsync($"      {firstLine}").ConfigureAwait(false);
                    rank++;
                }
            }
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or ConfigException or KnowledgeException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
    }

    private static string Usage() => """
        usage: Reactifact.KnowledgeBase [--docs <dir>] [--db <path>] [--state <path>]
                                        [--store json|sqlite] [--cache <path>]
                                        [--query <text>] [--top-k <n>] [--max-tokens <n>]
        """;

    private sealed record Options(
        string Docs,
        string Db,
        string? State,
        string Store,
        string Cache,
        string Query,
        int TopK,
        int MaxTokens)
    {
        public static Options Parse(string[] args)
        {
            var docs = "docs/en";
            var db = ".reactifact/knowledge.db";
            string? state = null;
            var store = "json";
            var cache = ".reactifact/knowledge/embeddings";
            var query = "";
            var topK = 5;
            var maxTokens = 400;
            for (var index = 0; index < args.Length; index++)
            {
                var name = args[index];
                string Value() => index + 1 < args.Length
                    ? args[++index]
                    : throw new ArgumentException($"missing value for {name}");
                switch (name)
                {
                    case "--docs": docs = Value(); break;
                    case "--db": db = Value(); break;
                    case "--state": state = Value(); break;
                    case "--store":
                        store = Value().ToLowerInvariant();
                        if (store is not ("json" or "sqlite"))
                        {
                            throw new ArgumentException("--store must be json or sqlite");
                        }
                        break;
                    case "--cache": cache = Value(); break;
                    case "--query": query = Value(); break;
                    case "--top-k": topK = int.Parse(Value()); break;
                    case "--max-tokens": maxTokens = int.Parse(Value()); break;
                    case "--qdrant-url":
                        throw new ArgumentException("--qdrant-url is not ported yet; use the SQLite index");
                    default:
                        throw new ArgumentException($"unknown option '{name}'");
                }
            }
            return new Options(docs, db, state, store, cache, query, topK, maxTokens);
        }
    }
}
