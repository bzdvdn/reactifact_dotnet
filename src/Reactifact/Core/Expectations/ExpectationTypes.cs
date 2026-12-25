using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Machine-readable comparison kinds for typed expectations.</summary>
public enum ExpectationOp
{
    /// <summary>Actual value equals the expected value.</summary>
    Eq,

    /// <summary>Actual value does not equal the expected value.</summary>
    Ne,

    /// <summary>Actual value is a member of the expected sequence, mapping or string.</summary>
    In,

    /// <summary>Actual value is not a member of the expected sequence, mapping or string.</summary>
    NotIn,

    /// <summary>Field or value exists and is not null.</summary>
    Exists,

    /// <summary>Field or value is missing or null.</summary>
    NotExists,

    /// <summary>Actual value is greater than the expected value.</summary>
    Gt,

    /// <summary>Actual value is greater than or equal to the expected value.</summary>
    Ge,

    /// <summary>Actual value is less than the expected value.</summary>
    Lt,

    /// <summary>Actual value is less than or equal to the expected value.</summary>
    Le,

    /// <summary>Actual string, sequence or mapping contains the expected value.</summary>
    Contains,

    /// <summary>Actual string representation matches the expected regular expression.</summary>
    Matches,
}

/// <summary>What to do when an expectation fails before commit.</summary>
public enum ExpectationAction
{
    /// <summary>Raise <see cref="ExpectationViolation"/> and commit nothing for the node.</summary>
    Block,

    /// <summary>Record an <see cref="ExpectationResult"/> artifact and let the run continue.</summary>
    Flag,
}

/// <summary>One typed expectation over a produced artifact (or a dotted field of it).</summary>
public sealed record Expectation
{
    /// <summary>Stable unique expectation id (non-empty, unique across a flow).</summary>
    public required string Id { get; init; }

    /// <summary>Human-readable description of the expectation.</summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// Artifact type name, full CLR name or stable type id; empty applies to
    /// every produced artifact type.
    /// </summary>
    public string ArtifactType { get; init; } = "";

    /// <summary>Dotted property/key/index path; empty checks the whole artifact payload.</summary>
    public string Field { get; init; } = "";

    /// <summary>Comparison kind.</summary>
    public required ExpectationOp Op { get; init; }

    /// <summary>Expected value for the comparison.</summary>
    public object? Value { get; init; }

    /// <summary>Optional failure message overriding the generated one.</summary>
    public string Message { get; init; } = "";
}

/// <summary>Typed outcome of evaluating one expectation against one artifact.</summary>
public sealed record ExpectationResult
{
    /// <summary>Id of the evaluated expectation.</summary>
    public string ExpectationId { get; init; } = "";

    /// <summary>Id of the checked artifact.</summary>
    public string ArtifactId { get; init; } = "";

    /// <summary>Artifact type name checked by this result.</summary>
    public string ArtifactType { get; init; } = "";

    /// <summary>Version of the checked artifact (or the version that would be committed).</summary>
    public int ArtifactVersion { get; init; }

    /// <summary>True when the comparison passed.</summary>
    public bool Passed { get; init; }

    /// <summary>Comparison kind that was evaluated.</summary>
    public ExpectationOp Op { get; init; }

    /// <summary>Dotted field path that was checked, when any.</summary>
    public string Field { get; init; } = "";

    /// <summary>Rendered expected value.</summary>
    public string Expected { get; init; } = "";

    /// <summary>Rendered actual value.</summary>
    public string Actual { get; init; } = "";

    /// <summary>Failure message; empty when passed.</summary>
    public string Message { get; init; } = "";

    /// <summary>SHA-256 of the expectation manifest that contained this expectation.</summary>
    public string ManifestSha256 { get; init; } = "";
}

/// <summary>Raised when an expectation with <see cref="ExpectationAction.Block"/> fails pre-commit.</summary>
public sealed class ExpectationViolation : Exception
{
    /// <summary>Creates a violation from the failed expectation result.</summary>
    /// <param name="result">Failed expectation result.</param>
    public ExpectationViolation(ExpectationResult result)
        : base(BuildMessage(result ?? throw new ArgumentNullException(nameof(result))))
    {
        Result = result;
    }

    /// <summary>The failed expectation result.</summary>
    public ExpectationResult Result { get; }

    /// <summary>Id of the failed expectation.</summary>
    public string ExpectationId => Result.ExpectationId;

    /// <summary>Id of the artifact that failed the expectation.</summary>
    public string ArtifactId => Result.ArtifactId;

    /// <summary>Manifest hash of the flow expectations.</summary>
    public string ManifestSha256 => Result.ManifestSha256;

    /// <summary>Serializable representation of the violation.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["error"] = nameof(ExpectationViolation),
        ["message"] = Message,
        ["result"] = Result,
    };

    private static string BuildMessage(ExpectationResult result) =>
        $"expectation '{result.ExpectationId}' failed on " +
        $"{(string.IsNullOrEmpty(result.ArtifactType) ? "artifact" : result.ArtifactType)} " +
        $"'{result.ArtifactId}': {result.Message}";
}

/// <summary>Content-addressed pre-registration of a Flow's expectations.</summary>
public sealed record ExpectationManifest
{
    /// <summary>Schema version of the manifest payload.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Expectations sorted by id.</summary>
    public IReadOnlyList<Expectation> Expectations { get; init; } = [];

    /// <summary>SHA-256 digest of the canonical manifest payload.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string ManifestSha256 { get; init; } = "";
}
