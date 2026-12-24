namespace Reactifact.Sandbox;

/// <summary>Backend-neutral execution constraints for one sandbox session.</summary>
public class SandboxPolicy
{
    private double _timeout = 60.0;
    private string _workdir = "/workspace";
    private int _maxOutputChars = 20_000;
    private int _maxOutputBytes = 1_000_000;

    /// <summary>Command timeout in seconds (default 60).</summary>
    public double Timeout
    {
        get => _timeout;
        init
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(Timeout), "timeout must be positive");
            }
            _timeout = value;
        }
    }

    /// <summary>Whether network access is allowed (default false).</summary>
    public bool Network { get; init; }

    /// <summary>Absolute workspace directory inside the sandbox (default <c>/workspace</c>).</summary>
    public string Workdir
    {
        get => _workdir;
        init
        {
            if (string.IsNullOrWhiteSpace(value) || !value.StartsWith('/'))
            {
                throw new ArgumentOutOfRangeException(nameof(Workdir), "workdir must be an absolute path");
            }
            _workdir = value;
        }
    }

    /// <summary>Maximum captured stdout/stderr characters per stream (default 20000).</summary>
    public int MaxOutputChars
    {
        get => _maxOutputChars;
        init
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxOutputChars), "max_output_chars must be positive");
            }
            _maxOutputChars = value;
        }
    }

    /// <summary>Maximum captured output bytes per stream (default 1000000).</summary>
    public int MaxOutputBytes
    {
        get => _maxOutputBytes;
        init
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxOutputBytes), "max_output_bytes must be positive");
            }
            _maxOutputBytes = value;
        }
    }
}
