namespace Reactifact;

/// <summary>Best-effort sink for finished run traces (for example OTLP/Langfuse).</summary>
public interface ITraceExporter
{
    /// <summary>Exports one finished trace; failures are isolated by the runtime.</summary>
    ValueTask ExportAsync(RunTrace trace, CancellationToken cancellationToken = default);
}
