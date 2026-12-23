namespace Reactifact.Logging;

/// <summary>Rolling file sink configuration.</summary>
public sealed class LogFileOptions
{
    /// <summary>Log file path. Required when the file sink is enabled.</summary>
    public string Path { get; set; } = "";

    /// <summary>Rolling mode: <c>day</c> (default) or <c>none</c>.</summary>
    public string Rolling { get; set; } = "day";

    /// <summary>Number of days of rolled files to retain (default 7; 0 disables cleanup).</summary>
    public int RetainDays { get; set; } = 7;

    /// <summary>Validates file sink settings.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            throw new ArgumentException("File.Path must be non-empty when the file log sink is enabled", nameof(Path));
        }
        if (Rolling is not ("day" or "none"))
        {
            throw new ArgumentException("File.Rolling must be 'day' or 'none'", nameof(Rolling));
        }
        if (RetainDays < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(RetainDays), "File.RetainDays must be >= 0");
        }
    }
}
