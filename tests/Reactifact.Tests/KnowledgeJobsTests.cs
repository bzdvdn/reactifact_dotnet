using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AI;
using Reactifact.Cli;
using Reactifact.Knowledge.Cli;
using Reactifact.Knowledge;
using Reactifact.KnowledgeExample;

namespace Reactifact.Tests;

public class KnowledgeJobsTests
{
    public static class CliRegistry
    {
        public static IPipelineRegistry Registry => new DictionaryPipelineRegistry(new Dictionary<string, Func<KnowledgePipeline>>
        {
            ["docs"] = () => new KnowledgePipeline(
                InMemoryConnector.FromText(new Dictionary<string, string>
                {
                    ["guide.md"] = "# Guide\n\nKnowledge jobs work.",
                }, "docs"),
                new HashEmbedder(16),
                index: new MemoryIndex()),
        });
    }

    private sealed class SlowExtractor : IExtractor
    {
        private int _active;
        private int _max;
        public int MaxConcurrency => Volatile.Read(ref _max);

        public async ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref _active);
            int observed;
            do
            {
                observed = Volatile.Read(ref _max);
                if (current <= observed)
                {
                    break;
                }
            }
            while (Interlocked.CompareExchange(ref _max, current, observed) != observed);
            try
            {
                await Task.Delay(30, cancellationToken);
                return new Document
                {
                    Uri = document.Uri,
                    Title = document.Uri,
                    Sections = [new Section("body", Encoding.UTF8.GetString(document.Data))],
                };
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private sealed class FailingExtractor : IExtractor
    {
        public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Uri.StartsWith("bad", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("bad document");
            }
            return ValueTask.FromResult(new Document
            {
                Uri = document.Uri,
                Title = document.Uri,
                Sections = [new Section("body", Encoding.UTF8.GetString(document.Data))],
            });
        }
    }

    private sealed class BlockingConnector : IConnector
    {
        public string SourceId => "slow";
        public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return [];
        }
    }

    [Fact]
    public async Task SqliteJobLedger_Claims_Dedupes_Cancels_And_Persists_History()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "jobs.sqlite3");
            var ledger = new SqliteJobLedger(path);
            var spec = new IngestSpec { SourceId = "docs", StatePath = Path.Combine(directory, "state.db") };
            var job = await ledger.EnqueueAsync(spec);
            Assert.NotNull(job);
            Assert.Equal(JobStatus.Queued, job!.Status);
            Assert.Null(await ledger.EnqueueAsync(spec));
            Assert.Equal(job.Id, (await ledger.ActiveAsync("docs"))!.Id);

            var claimed = await ledger.ClaimAsync(job.Id, "worker-1");
            Assert.NotNull(claimed);
            Assert.Equal(JobStatus.Running, claimed!.Status);
            Assert.Equal(1, claimed.Attempt);
            Assert.Equal("worker-1", claimed.Worker);
            Assert.Null(await ledger.ClaimAsync(job.Id, "worker-2"));

            await ledger.HeartbeatAsync(job.Id);
            await ledger.CancelAsync(job.Id);
            Assert.True((await ledger.GetAsync(job.Id))!.CancelRequested);
            await ledger.FinishAsync(job.Id, new IngestReport
            {
                SourceId = "docs",
                DocumentsIngested = 2,
                ChunksIndexed = 3,
                DocumentsChanged = 2,
                DurationMs = 12.5,
            });
            var reopened = new SqliteJobLedger(path);
            var finished = await reopened.GetAsync(job.Id);
            Assert.NotNull(finished);
            Assert.Equal(JobStatus.Ok, finished!.Status);
            Assert.True(finished.CancelRequested);
            Assert.NotNull(finished.FinishedAt);
            Assert.Equal(2, StatInt(finished.Stats, "documents_ingested"));
            Assert.Equal("docs", finished.SourceId);

            var failedJob = await reopened.EnqueueAsync(new IngestSpec { SourceId = "other" });
            await reopened.ClaimAsync(failedJob!.Id, "worker");
            await reopened.FailAsync(failedJob.Id, "boom", "permanent");
            var failed = await reopened.GetAsync(failedJob.Id);
            Assert.Equal(JobStatus.Failed, failed!.Status);
            Assert.Equal("permanent", failed.ErrorKind);
            var cancelledJob = await reopened.EnqueueAsync(new IngestSpec { SourceId = "third" });
            await reopened.ClaimAsync(cancelledJob!.Id, "worker");
            await reopened.CancelledAsync(cancelledJob.Id, "stop");
            Assert.Equal(JobStatus.Cancelled, (await reopened.GetAsync(cancelledJob.Id))!.Status);
            Assert.True((await reopened.ListAsync(status: "failed")).All(item => item.Status == JobStatus.Failed));
            Assert.Equal(3, (await reopened.ListAsync(limit: 10)).Count);
            Assert.Single(await reopened.ListAsync(sourceId: "docs"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task JobRunner_Runs_Registry_Records_Ledger_And_Skips_Active_Job()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var ledger = new SqliteJobLedger(Path.Combine(directory, "jobs.sqlite3"));
            var registry = new DictionaryPipelineRegistry(new Dictionary<string, Func<KnowledgePipeline>>
            {
                ["docs"] = () => new KnowledgePipeline(
                    InMemoryConnector.FromText(new Dictionary<string, string>
                    {
                        ["a.md"] = "# A\n\nalpha",
                        ["b.md"] = "# B\n\nbeta",
                    }, "docs"),
                    new HashEmbedder(8),
                    index: new MemoryIndex()),
            });
            var spec = new IngestSpec
            {
                SourceId = "docs",
                Incremental = true,
                StatePath = Path.Combine(directory, "state.json"),
            };
            var reports = await KnowledgeJobRunner.RunSpecsAsync([spec], registry, ledger, "worker-1",
                heartbeatEvery: TimeSpan.FromMilliseconds(10), cancelPoll: TimeSpan.FromMilliseconds(10));
            var report = Assert.Single(reports);
            Assert.Equal(IngestStatus.Ok, report.Status);
            Assert.Equal(2, report.DocumentsIngested);
            Assert.Equal(2, report.ChunksIndexed);
            var jobs = await ledger.ListAsync("docs");
            var job = Assert.Single(jobs);
            Assert.Equal(JobStatus.Ok, job.Status);
            Assert.Equal(2, StatInt(job.Stats, "documents_ingested"));

            var active = await ledger.EnqueueAsync(spec);
            Assert.NotNull(active);
            var skipped = await KnowledgeJobRunner.RunSpecsAsync([spec], registry, ledger, "worker-2");
            Assert.True(Assert.Single(skipped).Skipped);
            Assert.Equal("already running", skipped[0].Reason);
            Assert.Equal(JobStatus.Queued, (await ledger.GetAsync(active!.Id))!.Status);
            Assert.Throws<ConfigException>(() => registry.Build("missing"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task JobRunner_Cancels_Blocked_Pipeline_And_Classifies_Failures()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-runner-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var ledger = new SqliteJobLedger(Path.Combine(directory, "jobs.sqlite3"));
            var registry = new DictionaryPipelineRegistry(new Dictionary<string, Func<KnowledgePipeline>>
            {
                ["slow"] = () => new KnowledgePipeline(new BlockingConnector(), new HashEmbedder(8), index: new MemoryIndex()),
                ["broken"] = () => throw new SourceException("source unreachable"),
            });
            var spec = new IngestSpec { SourceId = "slow" };
            var run = KnowledgeJobRunner.RunSpecsAsync([spec], registry, ledger, "worker",
                heartbeatEvery: TimeSpan.FromMilliseconds(20), cancelPoll: TimeSpan.FromMilliseconds(20));
            JobRecord? active = null;
            for (var attempt = 0; attempt < 100 && active is null; attempt++)
            {
                active = await ledger.ActiveAsync("slow");
                if (active is not null && active.Status == JobStatus.Running)
                {
                    break;
                }
                await Task.Delay(20);
            }
            Assert.NotNull(active);
            await ledger.CancelAsync(active!.Id);
            var reports = await run;
            Assert.True(Assert.Single(reports).Skipped);
            Assert.Equal("cancelled", reports[0].Reason);
            Assert.Equal(JobStatus.Cancelled, (await ledger.GetAsync(active.Id))!.Status);

            var failedReports = await KnowledgeJobRunner.RunSpecsAsync([new IngestSpec { SourceId = "broken" }], registry, ledger, "worker");
            Assert.Equal(IngestStatus.Failed, Assert.Single(failedReports).Status);
            var failedJob = Assert.Single(await ledger.ListAsync("broken"));
            Assert.Equal(JobStatus.Failed, failedJob.Status);
            Assert.Equal("transient", failedJob.ErrorKind);
            Assert.Equal(FailureKind.Transient, JobFailureClassifier.Classify(new TimeoutException("slow")));
            Assert.Equal(FailureKind.Permanent, JobFailureClassifier.Classify(new InvalidOperationException("bad")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task JobRunner_Bounds_Hanging_Ledger_Calls_And_Stops_Background_Loops()
    {
        var registry = new DictionaryPipelineRegistry(new Dictionary<string, Func<KnowledgePipeline>>
        {
            ["docs"] = () => new KnowledgePipeline(
                InMemoryConnector.FromText(new Dictionary<string, string> { ["a.md"] = "# A\n\nalpha" }, "docs"),
                new HashEmbedder(8),
                index: new MemoryIndex()),
        });
        var ledger = new HangingLedger();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var reports = await KnowledgeJobRunner.RunSpecsAsync(
            [new IngestSpec { SourceId = "docs" }],
            registry,
            ledger,
            "worker",
            heartbeatEvery: TimeSpan.FromMilliseconds(10),
            cancelPoll: TimeSpan.FromMilliseconds(10),
            ledgerCallTimeout: TimeSpan.FromMilliseconds(50));

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"runner took {stopwatch.Elapsed}");
        Assert.Equal(IngestStatus.Failed, Assert.Single(reports).Status);
        Assert.True(ledger.FinishAttempted);
        Assert.True(ledger.FailAttempted);
    }

    private sealed class HangingLedger : IJobLedger
    {
        private JobRecord? _record;
        public bool FinishAttempted;
        public bool FailAttempted;

        public ValueTask<JobRecord?> EnqueueAsync(IngestSpec spec, CancellationToken cancellationToken = default)
        {
            _record = new JobRecord
            {
                Id = "job-1",
                SourceId = spec.SourceId,
                Status = JobStatus.Queued,
            };
            return ValueTask.FromResult<JobRecord?>(_record);
        }

        public ValueTask<JobRecord?> ClaimAsync(string jobId, string worker, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_record);

        public async ValueTask HeartbeatAsync(string jobId, CancellationToken cancellationToken = default) =>
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        public async ValueTask FinishAsync(string jobId, IngestReport report, CancellationToken cancellationToken = default)
        {
            FinishAttempted = true;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public async ValueTask FailAsync(string jobId, string error, string kind, CancellationToken cancellationToken = default)
        {
            FailAttempted = true;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public ValueTask CancelAsync(string jobId, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask CancelledAsync(string jobId, string reason = "cancelled", CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask<JobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_record);

        public ValueTask<JobRecord?> ActiveAsync(string sourceId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_record);

        public ValueTask<IReadOnlyList<JobRecord>> ListAsync(
            string? sourceId = null, string? status = null, int limit = 50, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<JobRecord>>([]);
    }

    [Fact]
    public async Task KnowledgeRefresher_Runs_On_Start_And_Serializes_Calls()
    {
        var calls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var refresher = new KnowledgeRefresher(async token =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await gate.Task.WaitAsync(token);
            return "done";
        }, TimeSpan.Zero, runOnStart: true);
        refresher.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(refresher.Running);
        var second = refresher.RefreshAsync();
        Assert.False(second.IsCompleted);
        gate.SetResult();
        Assert.Equal("done", await second);
        Assert.Equal("done", refresher.LastResult);
        Assert.Equal(2, calls);
        await refresher.StopAsync();
    }

    [Fact]
    public async Task Pipeline_Processes_Documents_Concurrently_And_Offload_Timeout_Works()
    {
        var documents = Enumerable.Range(0, 4).ToDictionary(
            index => $"d{index}.md",
            index => $"# D{index}\n\ncontent {index}",
            StringComparer.Ordinal);
        var extractor = new SlowExtractor();
        var pipeline = new KnowledgePipeline(
            InMemoryConnector.FromText(documents),
            new HashEmbedder(8),
            extractor: extractor,
            index: new MemoryIndex(),
            documentConcurrency: 2,
            offload: new OffloadPolicy { Parsers = OffloadMode.Inline });
        var report = await pipeline.RunAsync();
        Assert.Equal(4, report.DocumentsIngested);
        Assert.Equal(4, report.ChunksIndexed);
        Assert.Equal(2, extractor.MaxConcurrency);

        var failing = new KnowledgePipeline(
            InMemoryConnector.FromText(new Dictionary<string, string>
            {
                ["good.md"] = "# Good\n\nok",
                ["bad.md"] = "# Bad\n\nno",
            }),
            new HashEmbedder(8),
            extractor: new FailingExtractor(),
            index: new MemoryIndex(),
            documentConcurrency: 2,
            offload: new OffloadPolicy { Parsers = OffloadMode.Inline });
        await Assert.ThrowsAsync<PipelineException>(() => failing.RunAsync().AsTask());

        var policy = new OffloadPolicy { Parsers = OffloadMode.Thread, Timeout = TimeSpan.FromMilliseconds(100) };
        await Assert.ThrowsAsync<TimeoutException>(() =>
            policy.RunAsync(OffloadMode.Thread, async cancellationToken =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                return 1;
            }).AsTask());
        Assert.Equal(42, await policy.RunAsync(OffloadMode.Inline, () => 42));
    }

    [Fact]
    public async Task Cli_Knowledge_Sync_And_Jobs_Work_With_Sqlite_Ledger()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kcli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var jobsDb = Path.Combine(directory, "jobs.sqlite3");
            var state = Path.Combine(directory, "state.sqlite3");
            var assembly = typeof(CliRegistry).Assembly.Location;
            var sync = await RunCliAsync(
                "knowledge", "sync", "--assembly", assembly, "--registry", typeof(CliRegistry).FullName!,
                "--source", "docs", "--jobs-db", jobsDb, "--state", state, "--json");
            Assert.True(sync.Code == 0, $"code={sync.Code} error={sync.Error} output={sync.Output}");
            Assert.Equal("", sync.Error);
            using (var document = JsonDocument.Parse(sync.Output))
            {
                var report = document.RootElement[0];
                Assert.Equal("docs", report.GetProperty("source_id").GetString());
                Assert.Equal("ok", report.GetProperty("status").GetString());
                Assert.Equal(1, report.GetProperty("documents_ingested").GetInt32());
            }
            var jobs = await RunCliAsync("knowledge", "jobs", "--jobs-db", jobsDb, "--json");
            Assert.Equal(0, jobs.Code);
            using (var document = JsonDocument.Parse(jobs.Output))
            {
                var job = document.RootElement[0];
                Assert.Equal("docs", job.GetProperty("source_id").GetString());
                Assert.Equal("ok", job.GetProperty("status").GetString());
                Assert.Equal(1, job.GetProperty("stats").GetProperty("documents_ingested").GetInt32());
            }
            var human = await RunCliAsync("knowledge", "jobs", "--jobs-db", jobsDb);
            Assert.Equal(0, human.Code);
            Assert.Contains("docs", human.Output);
            Assert.Contains("ok", human.Output);

            var missing = await RunCliAsync("knowledge", "sync", "--assembly", assembly,
                "--registry", typeof(CliRegistry).FullName!, "--source", "missing", "--jobs-db", jobsDb, "--state", state);
            Assert.Equal(1, missing.Code);
            Assert.Contains("unknown knowledge source", missing.Output);
            var badUsage = await RunCliAsync("knowledge", "sync");
            Assert.Equal(2, badUsage.Code);
            var badCron = await RunCliAsync("knowledge", "sync", "--assembly", assembly,
                "--registry", typeof(CliRegistry).FullName!, "--cron", "bad", "--jobs-db", jobsDb, "--state", state);
            Assert.Equal(2, badCron.Code);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Knowledge_Web_Exposes_Real_Job_Ledger()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kjobsweb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var dataDir = Path.Combine(directory, "data");
            Directory.CreateDirectory(Path.Combine(dataDir, "knowledge"));
            var ledger = new SqliteJobLedger(Path.Combine(dataDir, "knowledge", "jobs.sqlite3"));
            var queued = await ledger.EnqueueAsync(new IngestSpec { SourceId = "knowledge" });
            await using var web = KnowledgeServer.BuildWebApplication(
                url: null, dataDir: dataDir, provider: new FakeLLMProvider(), detectEnvironment: false);
            await web.StartAsync();
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
                var jobs = await client.GetStringAsync("/api/knowledge/jobs");
                Assert.Contains(queued!.Id, jobs);
                var alias = await client.GetStringAsync("/knowledge/api/knowledge/jobs?source=knowledge");
                Assert.Contains(queued.Id, alias);
                var one = await client.GetStringAsync($"/api/knowledge/jobs/{queued.Id}");
                Assert.Contains("\"queued\"", one);
                var cancel = await client.PostAsync($"/api/knowledge/jobs/{queued.Id}/cancel", null);
                Assert.Equal(System.Net.HttpStatusCode.OK, cancel.StatusCode);
                var cancelled = await client.GetStringAsync($"/knowledge/api/knowledge/jobs/{queued.Id}");
                Assert.Contains("\"cancel_requested\":true", cancelled);
                var missing = await client.GetAsync("/api/knowledge/jobs/missing");
                Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
            }
            finally
            {
                await web.StopAsync();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static int StatInt(IReadOnlyDictionary<string, object?> stats, string key)
    {
        var value = stats[key];
        return value is JsonElement element ? element.GetInt32() : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(int Code, string Output, string Error)> RunCliAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var knowledgeArgs = args.Length > 0 && args[0] == "knowledge" ? args[1..] : args;
        var code = await KnowledgeCliApp.RunAsync(knowledgeArgs, output, error, CancellationToken.None);
        return (code, output.ToString(), error.ToString());
    }
}
