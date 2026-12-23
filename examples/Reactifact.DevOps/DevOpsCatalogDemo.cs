using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Offline ToolCatalog walkthrough over the DevOps tool layer.</summary>
public static class DevOpsCatalogDemo
{
    /// <summary>Runs the catalog walkthrough: metadata, lazy load, search/invoke and selector.</summary>
    public static async Task RunAsync()
    {
        Console.WriteLine("devops catalog — metadata, lazy load, search/invoke, selector");
        var resources = DevOpsResources.Build(memoryBackend: new InMemoryKeyValueStore());
        var k8s = LLMTools.FromObject(new DevOpsK8sTools(resources.Require<IK8sClient>()));
        var gitlab = LLMTools.FromObject(new DevOpsGitLabTools(resources.Require<IGitLabClient>()));
        var ansible = LLMTools.FromObject(new DevOpsAnsibleTools(resources.Require<IAnsibleClient>()));
        var readTools = k8s.Where(tool => tool.Name == "kubectl_get")
            .Concat(gitlab).Concat(ansible).ToArray();
        var restart = k8s.Single(tool => tool.Name == "kubectl_restart");
        var deferred = new DeferredToolGroup
        {
            GroupId = "k8s-mutating",
            DisplayName = "Kubernetes mutations",
            Description = "Restart deployments (approval-gated)",
            Title = "Kubernetes mutations",
            ToolNames = ["kubectl_restart"],
            Tags = ["k8s", "mutating"],
            Keywords = ["restart", "rollout"],
            WhenToUse = "when the user explicitly asks to restart a deployment",
            Loader = _ => ValueTask.FromResult<IReadOnlyList<LLMTool>>([restart]),
        };
        var catalog = new LLMToolCatalog(readTools, [deferred], searchEnabled: true, invokeEnabled: true);
        var question = "какой статус пайплайна gitlab?";
        var target = DevOpsRouter.KeywordTarget(question);
        var selected = catalog.VisibleTools().Where(tool => tool.Group is null || tool.Group == target)
            .Select(tool => tool.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Console.WriteLine($"  visible for question: {string.Join(", ", selected)}");
        var loaded = await catalog.LoadGroupAsync("k8s-mutating", ["kubectl_restart"]);
        Console.WriteLine($"  loaded groups:        {string.Join(", ", catalog.LoadedGroupIds)}");
        var found = catalog.SearchResult("restart", limit: 5);
        Console.WriteLine($"  search hits:          {string.Join(", ", found.Select(item => item["name"]))}");
        var restartRecord = found.First(item => string.Equals(item["name"] as string, "kubectl_restart", StringComparison.Ordinal));
        Console.WriteLine($"  restart metadata:     mutating={restartRecord["mutating"]} requires_approval={restartRecord["requires_approval"]}");
        var pipeline = await catalog.InvokeAsync("gitlab_pipeline", "{\"project\":\"payments\"}", resources);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(pipeline, JsonDefaults.Options));
        var root = document.RootElement;
        Console.WriteLine($"  invoked pipeline:     gitlab_pipeline -> {root.GetProperty("pipelineId").GetString()} " +
                          $"({root.GetProperty("status").GetString()} at {root.GetProperty("stage").GetString()})");
        Console.WriteLine($"  loaded restart:       {loaded.Count(tool => tool.Name == "kubectl_restart")}");
    }
}
