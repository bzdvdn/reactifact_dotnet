using Reactifact;
using Reactifact.AI;
using Reactifact.Sandbox;

namespace Reactifact.Tests;

public class V048SandboxTests
{
    [Fact]
    public void Policy_Command_And_Result_Contracts_Validate()
    {
        var policy = new SandboxPolicy();
        Assert.Equal(60.0, policy.Timeout);
        Assert.False(policy.Network);
        Assert.Equal("/workspace", policy.Workdir);
        Assert.Equal(20_000, policy.MaxOutputChars);
        Assert.Equal(1_000_000, policy.MaxOutputBytes);
        var docker = new DockerSandboxPolicy();
        Assert.Equal("python:3.12-slim", docker.Image);
        Assert.Equal("1000:1000", docker.User);
        Assert.True(docker.ReadOnlyRoot);
        Assert.Equal("512m", docker.Memory);
        Assert.Equal(1.0, docker.Cpus);
        Assert.Equal(128, docker.PidsLimit);
        Assert.Equal("base", new E2BSandboxPolicy().Template);
        Assert.Throws<ArgumentOutOfRangeException>(() => new E2BSandboxPolicy { Template = "" });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SandboxPolicy { Timeout = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SandboxPolicy { Workdir = "relative" });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SandboxPolicy { MaxOutputChars = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DockerSandboxPolicy { Image = "" });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DockerSandboxPolicy { Cpus = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new DockerSandboxPolicy { PidsLimit = 0 });
        Assert.Equal(["/bin/sh", "-lc", "echo hi"], SandboxCommands.Normalize("echo hi").ToArray());
        Assert.Equal(["echo", "hi"], SandboxCommands.Normalize(new[] { "echo", "hi" }).ToArray());
        Assert.Throws<ArgumentException>(() => SandboxCommands.Normalize("  "));
        Assert.Throws<ArgumentException>(() => SandboxCommands.Normalize("a\0b"));
        Assert.Throws<ArgumentException>(() => SandboxCommands.Normalize(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => SandboxCommands.Normalize(new[] { "" }));
        Assert.True(new SandboxResult().Ok);
        Assert.False(new SandboxResult { ExitCode = 2 }.Ok);
        Assert.False(new SandboxResult { TimedOut = true }.Ok);
        Assert.False(new SandboxResult { OutputLimitExceeded = true }.Ok);
    }

    [Fact]
    public async Task FakeSandbox_Handles_Files_Commands_Responses_And_Lifecycle()
    {
        var backend = new FakeSandboxBackend(files: new Dictionary<string, object> { ["/workspace/base.txt"] = "base" });
        var box = await backend.OpenAsync();
        Assert.IsType<FakeSandbox>(box);
        Assert.Equal("fake", box.Backend);
        Assert.StartsWith("fake-", box.Id, StringComparison.Ordinal);
        Assert.Equal("base", System.Text.Encoding.UTF8.GetString(await box.ReadFileAsync("/workspace/base.txt")));
        await box.WriteFileAsync("/workspace/a.txt", "hello");
        await box.WriteFileAsync("/workspace/b.bin", new byte[] { 0, 1 });
        Assert.Equal(new byte[] { 0, 1 }, await box.ReadFileAsync("/workspace/b.bin"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => box.ReadFileAsync("/missing").AsTask());
        var result = await box.RunAsync(new[] { "echo", "hi" });
        Assert.True(result.Ok);
        Assert.Equal("fake", result.Backend);
        Assert.Equal(box.Id, result.SandboxId);
        Assert.Equal(["echo", "hi"], result.Command.ToArray());
        await box.CloseAsync();
        await box.CloseAsync();
        await Assert.ThrowsAsync<SandboxClosed>(() => box.RunAsync("echo hi").AsTask());
        await Assert.ThrowsAsync<SandboxClosed>(() => box.ReadFileAsync("/workspace/a.txt").AsTask());
        await Assert.ThrowsAsync<SandboxClosed>(() => box.WriteFileAsync("/workspace/c", "x").AsTask());

        await Assert.ThrowsAsync<SandboxUnavailable>(() => new FakeSandboxBackend(available: false).OpenAsync().AsTask());
        var stringBackend = new FakeSandboxBackend(
            responder: (_, argv) => ValueTask.FromResult<object?>("ran:" + string.Join(" ", argv)));
        var stringResult = await (await stringBackend.OpenAsync()).RunAsync("echo hi");
        Assert.Equal("ran:/bin/sh -lc echo hi", stringResult.Stdout);
        Assert.Equal(["/bin/sh", "-lc", "echo hi"], stringResult.Command.ToArray());

        var scripted = new FakeSandboxBackend(responses: [3, new SandboxResult { Stdout = "x" }]);
        var scriptedBox = await scripted.OpenAsync();
        Assert.Equal(3, (await scriptedBox.RunAsync("false")).ExitCode);
        Assert.Equal("x", (await scriptedBox.RunAsync("next")).Stdout);
        var errorBackend = new FakeSandboxBackend(responder: (_, _) => throw new InvalidOperationException("boom"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await (await errorBackend.OpenAsync()).RunAsync("x"));
        Assert.Equal("boom", error.Message);
        var badBackend = new FakeSandboxBackend(responder: (_, _) => ValueTask.FromResult<object?>(new object()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await (await badBackend.OpenAsync()).RunAsync("x"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await (await backend.OpenAsync()).RunAsync("x", timeout: 0));

        var resources = SandboxResources.Create(backend);
        Assert.Same(backend, resources.Get<ISandboxBackend>());
    }

    [Fact]
    public async Task SandboxTool_Executes_Ephemeral_And_Shared_Sessions_And_Formats_Output()
    {
        Assert.Throws<ArgumentException>(() => new SandboxTool());
        var open = await new FakeSandboxBackend().OpenAsync();
        Assert.Throws<ArgumentException>(() => new SandboxTool(backend: new FakeSandboxBackend(), sandbox: open));

        var backend = new FakeSandboxBackend(
            responder: (_, _) => ValueTask.FromResult<object?>(new SandboxResult { ExitCode = 0, Stdout = "out", Stderr = "err" }));
        var tool = new SandboxTool(backend: backend, name: "run", description: "Run it", destructive: true,
            env: new Dictionary<string, string> { ["TOKEN"] = "secret" });
        Assert.Equal("run", tool.Name);
        Assert.Equal("Run it", tool.Description);
        Assert.True(tool.Destructive);
        Assert.Contains("\"command\"", tool.ParametersSchema);
        var output = await tool.ExecuteAsync("echo hi", "/workspace");
        Assert.True(output.Ok);
        Assert.Equal("out\nerr", output.Text);
        Assert.Equal("out", output.Result.Stdout);
        Assert.True(backend.Sessions[0].Closed);
        Assert.Equal(["/bin/sh", "-lc", "echo hi"], backend.Sessions[0].Commands[0].ToArray());

        var scripted = new FakeSandboxBackend(responses: [
            new SandboxResult { ExitCode = 2, Stderr = "bad" },
            new SandboxResult(),
            new SandboxResult { ExitCode = 124, TimedOut = true },
            new SandboxResult { ExitCode = 137, OutputLimitExceeded = true, Stderr = "too much" },
        ]);
        var scriptedTool = new SandboxTool(backend: scripted);
        Assert.Equal("bad\n[exit code 2]", (await scriptedTool.ExecuteAsync("false")).Text);
        Assert.Equal("", (await scriptedTool.ExecuteAsync("true")).Text);
        Assert.Equal("[command timed out]", (await scriptedTool.ExecuteAsync("sleep")).Text);
        Assert.Equal("too much\n[output limit exceeded]", (await scriptedTool.ExecuteAsync("yes")).Text);

        var shared = await new FakeSandboxBackend().OpenAsync();
        var sharedTool = new SandboxTool(sandbox: shared, name: "shared");
        await sharedTool.ExecuteAsync("true");
        Assert.False(((FakeSandbox)shared).Closed);
        await shared.CloseAsync();

        await Assert.ThrowsAsync<SandboxUnavailable>(() =>
            new SandboxTool(backend: new FakeSandboxBackend(available: false)).ExecuteAsync("true").AsTask());

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("c1", "run", "{\"command\":\"echo hi\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var llmTool = new SandboxTool(backend: backend, name: "run").ToLLMTool();
        var loop = await Reactifact.AI.ToolLoop.RunAsync(provider, [LLMMessage.User("go")], [llmTool], new ToolLoopOptions());
        Assert.Equal(ToolLoopStatus.Completed, loop.Status);
        Assert.Equal("done", loop.FinalText);
    }

    [Fact]
    public async Task DockerBackend_Builds_Hardened_Args_And_Fails_Closed()
    {
        var backend = new DockerSandboxBackend(executable: "reactifact-missing-docker");
        Assert.Equal("docker", backend.Name);
        Assert.Equal(typeof(DockerSandboxPolicy), backend.PolicyType);
        Assert.Throws<ArgumentException>(() => new DockerSandboxBackend(runtime: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DockerSandboxBackend(operationTimeout: 0));
        await Assert.ThrowsAsync<ArgumentException>(() => backend.OpenAsync(new SandboxPolicy()).AsTask());
        await Assert.ThrowsAsync<SandboxUnavailable>(async () => await backend.OpenAsync());
        var args = string.Join(" ", backend.ContainerArgs("sbx", new DockerSandboxPolicy { Image = "img", Memory = "1g" }));
        foreach (var needle in new[] { "--detach", "--name sbx", "--network none", "--read-only", "--cap-drop ALL", "--security-opt no-new-privileges", "--memory 1g", "--memory-swap 1g", "--cpus 1", "--pids-limit 128", "--ulimit nofile=1024:1024", "img sleep infinity" })
        {
            Assert.Contains(needle, args);
        }
        var openArgs = string.Join(" ", backend.ContainerArgs("sbx", new DockerSandboxPolicy { Network = true, ReadOnlyRoot = false }));
        Assert.DoesNotContain("--network none", openArgs);
        Assert.DoesNotContain("--read-only", openArgs);
    }
}
