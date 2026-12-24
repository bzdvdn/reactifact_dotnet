using System.Diagnostics;
using System.Text;

namespace Reactifact.Sandbox;

/// <summary>
/// Optional Docker/Podman sandbox backend using the external CLI (no SDK).
/// Fails closed when the CLI is unavailable; never falls back to in-process execution.
/// </summary>
public sealed class DockerSandboxBackend : ISandboxBackend
{
    private readonly string _runtime;
    private readonly string _executable;
    private readonly double _operationTimeout;

    /// <summary>Creates a Docker/Podman backend.</summary>
    /// <param name="runtime">Runtime name (default <c>docker</c>; use <c>podman</c> for Podman).</param>
    /// <param name="executable">Optional executable override; defaults to <paramref name="runtime"/>.</param>
    /// <param name="defaultPolicy">Default Docker policy.</param>
    /// <param name="operationTimeout">Timeout for container lifecycle commands in seconds (default 120).</param>
    public DockerSandboxBackend(
        string runtime = "docker",
        string? executable = null,
        DockerSandboxPolicy? defaultPolicy = null,
        double operationTimeout = 120.0)
    {
        if (string.IsNullOrWhiteSpace(runtime))
        {
            throw new ArgumentException("runtime must be non-empty", nameof(runtime));
        }
        if (double.IsNaN(operationTimeout) || double.IsInfinity(operationTimeout) || operationTimeout <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(operationTimeout), "operation_timeout must be positive");
        }
        _runtime = runtime;
        _executable = string.IsNullOrWhiteSpace(executable) ? runtime : executable;
        _operationTimeout = operationTimeout;
        DefaultPolicy = defaultPolicy ?? new DockerSandboxPolicy();
    }

    /// <summary>Runtime name (<c>docker</c> or <c>podman</c>).</summary>
    public string Name => _runtime;

    /// <summary>Accepted policy type (<see cref="DockerSandboxPolicy"/>).</summary>
    public Type PolicyType => typeof(DockerSandboxPolicy);

    /// <summary>Default policy used when none is passed to <see cref="OpenAsync"/>.</summary>
    public DockerSandboxPolicy DefaultPolicy { get; }

    /// <summary>Executable used to invoke the runtime.</summary>
    public string Executable => _executable;

    /// <summary>Timeout for container lifecycle commands in seconds.</summary>
    public double OperationTimeout => _operationTimeout;

    /// <inheritdoc />
    public async ValueTask<ISandbox> OpenAsync(SandboxPolicy? policy = null, CancellationToken cancellationToken = default)
    {
        var selected = policy ?? DefaultPolicy;
        if (selected is not DockerSandboxPolicy dockerPolicy)
        {
            throw new ArgumentException(
                "DockerSandboxBackend requires DockerSandboxPolicy; pass a DockerSandboxPolicy or leave policy null",
                nameof(policy));
        }
        var name = "reactifact-sbx-" + Guid.NewGuid().ToString("N")[..12];
        var args = new List<string> { "run" };
        args.AddRange(ContainerArgs(name, dockerPolicy));
        try
        {
            var (code, stdout, stderr) = await RunCliAsync(args, timeout: _operationTimeout,
                maxOutputBytes: dockerPolicy.MaxOutputBytes, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (code != 0)
            {
                await CleanupAsync(name, cancellationToken).ConfigureAwait(false);
                var detail = Encoding.UTF8.GetString(stderr).Trim();
                throw new SandboxUnavailable(
                    $"{Name} could not start sandbox '{name}': {(detail.Length > 0 ? detail : $"exit code {code}")}");
            }
            var containerId = Encoding.UTF8.GetString(stdout).Trim();
            return new DockerSandbox(
                this,
                name,
                dockerPolicy,
                containerId.Length > 0 ? containerId : name);
        }
        catch (SandboxError)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await CleanupAsync(name, cancellationToken).ConfigureAwait(false);
            throw new SandboxUnavailable($"{Name} did not start sandbox '{name}' within {_operationTimeout}s");
        }
        catch (TimeoutException)
        {
            await CleanupAsync(name, cancellationToken).ConfigureAwait(false);
            throw new SandboxUnavailable($"{Name} did not start sandbox '{name}' within {_operationTimeout}s");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            await CleanupAsync(name, cancellationToken).ConfigureAwait(false);
            throw new SandboxUnavailable($"could not start sandbox runtime '{_executable}': {ex.Message}", ex);
        }
    }

    /// <summary>Builds the <c>run</c> arguments for a hardened container.</summary>
    public IReadOnlyList<string> ContainerArgs(string name, DockerSandboxPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(policy);
        var args = new List<string>
        {
            "--detach",
            "--name", name,
            "--label", "reactifact.sandbox=1",
            "--init",
            "--workdir", policy.Workdir,
            "--user", policy.User,
            "--env", "HOME=/tmp",
            "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges",
            "--tmpfs", $"{policy.Workdir}:rw,exec,nosuid,size={policy.WorkspaceSize},mode=1777",
            "--tmpfs", $"/tmp:rw,exec,nosuid,size={policy.TmpSize},mode=1777",
        };
        if (!policy.Network)
        {
            args.AddRange(["--network", "none"]);
        }
        if (policy.ReadOnlyRoot)
        {
            args.Add("--read-only");
        }
        if (policy.Memory is not null)
        {
            args.AddRange(["--memory", policy.Memory, "--memory-swap", policy.Memory]);
        }
        if (policy.Cpus is not null)
        {
            args.AddRange(["--cpus", policy.Cpus.Value.ToString("G", System.Globalization.CultureInfo.InvariantCulture)]);
        }
        if (policy.PidsLimit is not null)
        {
            args.AddRange(["--pids-limit", policy.PidsLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
        if (policy.NofileLimit is not null)
        {
            var limit = policy.NofileLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--ulimit", $"nofile={limit}:{limit}"]);
        }
        args.AddRange([policy.Image, "sleep", "infinity"]);
        return args;
    }

    internal async ValueTask CleanupAsync(string name, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(30.0, _operationTimeout)));
            await RunCliAsync(["rm", "-f", name], timeout: 30.0, maxOutputBytes: 1_000_000, cancellationToken: timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort cleanup; the original error is more useful.
        }
    }

    internal async ValueTask<(int Code, byte[] Stdout, byte[] Stderr)> RunCliAsync(
        IReadOnlyList<string> args,
        byte[]? input = null,
        double? timeout = null,
        int? maxOutputBytes = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _executable,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }
        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new SandboxUnavailable($"sandbox runtime '{_executable}' was not found");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            var message = ex.NativeErrorCode == 2
                ? $"sandbox runtime '{_executable}' was not found on PATH"
                : $"could not start sandbox runtime '{_executable}': {ex.Message}";
            throw new SandboxUnavailable(message, ex);
        }
        using (process)
        {
            using var stdoutBuffer = new MemoryStream();
            using var stderrBuffer = new MemoryStream();
            var outTask = process.StandardOutput.BaseStream.CopyToAsync(stdoutBuffer, cancellationToken);
            var errTask = process.StandardError.BaseStream.CopyToAsync(stderrBuffer, cancellationToken);
            if (input is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout is not null)
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout.Value));
            }
            try
            {
                await Task.WhenAll(outTask, errTask, process.WaitForExitAsync(timeoutCts.Token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // Process already exited.
                }
                if (timeout is not null && !cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"sandbox runtime timed out after {timeout.Value}s");
                }
                throw;
            }
            var stdout = stdoutBuffer.ToArray();
            var stderr = stderrBuffer.ToArray();
            if (maxOutputBytes is { } limit && (stdout.Length > limit || stderr.Length > limit))
            {
                throw new SandboxError($"command output exceeded {limit} bytes");
            }
            return (process.ExitCode, stdout, stderr);
        }
    }
}
