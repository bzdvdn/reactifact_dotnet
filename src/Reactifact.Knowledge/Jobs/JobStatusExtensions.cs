namespace Reactifact.Knowledge;

/// <summary>String conversions for <see cref="JobStatus"/>.</summary>
public static class JobStatusExtensions
{
    /// <summary>Lowercase wire name used by ledgers and JSON APIs.</summary>
    public static string ToWireValue(this JobStatus status) => status switch
    {
        JobStatus.Queued => "queued",
        JobStatus.Running => "running",
        JobStatus.Ok => "ok",
        JobStatus.Partial => "partial",
        JobStatus.Failed => "failed",
        JobStatus.Cancelled => "cancelled",
        JobStatus.Skipped => "skipped",
        _ => status.ToString().ToLowerInvariant(),
    };

    /// <summary>Parses a lowercase or case-insensitive wire value.</summary>
    public static JobStatus ParseJobStatus(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value.Trim().ToLowerInvariant() switch
        {
            "queued" => JobStatus.Queued,
            "running" => JobStatus.Running,
            "ok" => JobStatus.Ok,
            "partial" => JobStatus.Partial,
            "failed" => JobStatus.Failed,
            "cancelled" => JobStatus.Cancelled,
            "skipped" => JobStatus.Skipped,
            _ => throw new ConfigException($"unknown job status '{value}'"),
        };
    }
}
