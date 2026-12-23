namespace Reactifact;

/// <summary>Thrown by <see cref="EvalReport.EnsurePassed"/> when at least one case failed.</summary>
/// <param name="report">The failing report.</param>
public sealed class EvalFailedException(EvalReport report)
    : Exception($"eval '{report.Name}' failed: {report.Failed}/{report.Total} case(s) failed")
{
    /// <summary>The failing report.</summary>
    public EvalReport Report { get; } = report;
}
