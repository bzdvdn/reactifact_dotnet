using System.Diagnostics;
using System.Globalization;
using Reactifact;

namespace Reactifact.Benchmarks;

internal static class Program
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Payment(double Amount, string Currency);

    public static async Task<int> Main(string[] args)
    {
        var iterations = ParseOption(args, "--iterations", 2_000);
        if (iterations < 1)
        {
            Console.Error.WriteLine("--iterations must be positive");
            return 2;
        }
        var check = args.Contains("--check", StringComparer.Ordinal);
        Console.WriteLine($"Reactifact benchmarks: iterations={iterations.ToString(CultureInfo.InvariantCulture)}");
        await BenchmarkFlowAsync(iterations).ConfigureAwait(false);
        var patchOk = BenchmarkContextPatch(iterations, check);
        BenchmarkExpectations(Math.Max(iterations * 25, 10_000));
        BenchmarkContextHashing(Math.Max(iterations * 5, 1_000));
        return patchOk ? 0 : 1;
    }

    private static async Task BenchmarkFlowAsync(int iterations)
    {
        var flow = new Flow("benchmark");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text.ToUpperInvariant()),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();
        for (var i = 0; i < Math.Min(iterations, 100); i++)
        {
            await app.RunAsync(new Seed("warmup")).ConfigureAwait(false);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            await app.RunAsync(new Seed($"run-{i}")).ConfigureAwait(false);
        }
        stopwatch.Stop();
        Report("flow.run", iterations, stopwatch.Elapsed, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
    }

    private static void BenchmarkExpectations(int iterations)
    {
        var expectation = new Expectation
        {
            Id = "bench-positive",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Ge,
            Value = 0,
        };
        var payment = new Payment(10, "USD");
        for (var i = 0; i < Math.Min(iterations, 1000); i++)
        {
            Expectations.Evaluate(expectation, payment, "payment:0", artifactVersion: 1);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            Expectations.Evaluate(expectation, payment, "payment:" + i, artifactVersion: 1);
        }
        stopwatch.Stop();
        Report("expectations.evaluate", iterations, stopwatch.Elapsed,
            GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
    }

    private static bool BenchmarkContextPatch(int iterations, bool check)
    {
        const int size = 10_000;
        var context = new Context();
        for (var i = 0; i < size; i++)
        {
            context.Create(new Payment(i, "USD"), $"payment:{i}");
        }
        context.DrainEvents();
        var count = Math.Clamp(iterations, 100, 2_000);
        for (var i = 0; i < Math.Min(count, 50); i++)
        {
            context.ApplyPatch(new Patch().Update($"payment:{i}", new Payment(i + 1, "USD")));
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < count; i++)
        {
            context.ApplyPatch(new Patch().Update($"payment:{i % size}", new Payment(i + size + 1, "USD")));
        }
        stopwatch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        Report("context.applyPatch(10k artifacts)", count, stopwatch.Elapsed, allocated);
        const long maxAllocatedPerPatch = 256 * 1024;
        var allocatedPerPatch = allocated / count;
        if (check && allocatedPerPatch > maxAllocatedPerPatch)
        {
            Console.Error.WriteLine(
                $"benchmark check failed: context.applyPatch allocated {allocatedPerPatch} B/op " +
                $"(limit {maxAllocatedPerPatch} B/op); patch application may be copying the whole context");
            return false;
        }
        return true;
    }

    private static void BenchmarkContextHashing(int iterations)
    {
        var context = new Context();
        for (var i = 0; i < 100; i++)
        {
            context.Create(new Payment(i, "USD"), $"payment:{i}");
        }
        for (var i = 0; i < Math.Min(iterations, 200); i++)
        {
            ContextHashing.ContextHash(context);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            ContextHashing.ContextHash(context);
        }
        stopwatch.Stop();
        Report("context.hash(100 artifacts)", iterations, stopwatch.Elapsed,
            GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
    }

    private static void Report(string name, int iterations, TimeSpan elapsed, long allocated)
    {
        var perOpMs = elapsed.TotalMilliseconds / iterations;
        var perOpUs = perOpMs * 1000.0;
        var opsPerSecond = elapsed.TotalSeconds > 0 ? iterations / elapsed.TotalSeconds : 0;
        var allocatedPerOp = allocated / iterations;
        Console.WriteLine(
            $"{name,-34} {iterations,8} ops  {perOpUs,9:F2} us/op  " +
            $"{opsPerSecond,12:F0} ops/s  {allocatedPerOp,10} B/op");
    }

    private static int ParseOption(string[] args, string name, int fallback)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length &&
                int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }
        }
        return fallback;
    }
}
