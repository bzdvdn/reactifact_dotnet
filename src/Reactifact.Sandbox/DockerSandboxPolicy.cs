namespace Reactifact.Sandbox;

/// <summary>Docker/Podman constraints on top of <see cref="SandboxPolicy"/>.</summary>
public sealed class DockerSandboxPolicy : SandboxPolicy
{
    private string _image = "python:3.12-slim";
    private string _user = "1000:1000";
    private string _workspaceSize = "256m";
    private string _tmpSize = "64m";
    private double? _cpus = 1.0;
    private int? _pidsLimit = 128;
    private int? _nofileLimit = 1024;

    /// <summary>Container image (default <c>python:3.12-slim</c>).</summary>
    public string Image
    {
        get => _image;
        init
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentOutOfRangeException(nameof(Image), "image must be non-empty");
            }
            _image = value;
        }
    }

    /// <summary>Container user (default <c>1000:1000</c>).</summary>
    public string User
    {
        get => _user;
        init
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentOutOfRangeException(nameof(User), "user must be non-empty");
            }
            _user = value;
        }
    }

    /// <summary>Memory limit including swap (default <c>512m</c>).</summary>
    public string? Memory { get; init; } = "512m";

    /// <summary>CPU limit (default 1.0).</summary>
    public double? Cpus
    {
        get => _cpus;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(Cpus), "cpus must be positive");
            }
            _cpus = value;
        }
    }

    /// <summary>PID limit (default 128).</summary>
    public int? PidsLimit
    {
        get => _pidsLimit;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(PidsLimit), "pids_limit must be positive");
            }
            _pidsLimit = value;
        }
    }

    /// <summary>Mount the root filesystem read-only (default true).</summary>
    public bool ReadOnlyRoot { get; init; } = true;

    /// <summary>Workspace tmpfs size (default <c>256m</c>).</summary>
    public string WorkspaceSize
    {
        get => _workspaceSize;
        init
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentOutOfRangeException(nameof(WorkspaceSize), "workspace_size must be non-empty");
            }
            _workspaceSize = value;
        }
    }

    /// <summary>Temporary directory tmpfs size (default <c>64m</c>).</summary>
    public string TmpSize
    {
        get => _tmpSize;
        init
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentOutOfRangeException(nameof(TmpSize), "tmp_size must be non-empty");
            }
            _tmpSize = value;
        }
    }

    /// <summary>File descriptor limit (default 1024).</summary>
    public int? NofileLimit
    {
        get => _nofileLimit;
        init
        {
            if (value is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(NofileLimit), "nofile_limit must be positive");
            }
            _nofileLimit = value;
        }
    }
}
