using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>
/// Assembly of the DevOps flow: router → three specialist tool agents (or
/// deterministic fallback specialists) → report render + post-commit memory.
/// Node steps live in <c>Steps/</c>; this type only wires them together.
/// </summary>
public static class DevOpsFlow
{
    static DevOpsFlow()
    {
        ArtifactTypes.Register<UserMsg>();
        ArtifactTypes.Register<ChatReply>();
        ArtifactTypes.Register<K8sProblem>();
        ArtifactTypes.Register<GitlabProblem>();
        ArtifactTypes.Register<AnsibleProblem>();
        ArtifactTypes.Register<K8sReport>();
        ArtifactTypes.Register<GitlabReport>();
        ArtifactTypes.Register<AnsibleReport>();
        ArtifactTypes.Register<ToolAgentReply>();
        ArtifactTypes.Register<ToolApprovalAnswer>();
        ArtifactTypes.Register<ToolClarifyAnswer>();
        ArtifactTypes.Register<MemoryWritePayload>();
    }

    /// <summary>Builds and compiles an application from per-user resources.</summary>
    public static Application BuildApplication(
        RuntimeResources resources,
        ITraceStore? traceStore = null,
        Budget? budget = null,
        Flow? flow = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var provider = resources.TryGet<ILLMProvider>();
        var effectiveFlow = flow ?? (provider is null
            ? BuildFallbackFlow()
            : BuildAgentFlow(provider, resources));
        var config = new RunConfig
        {
            Resources = resources,
            Traces = true,
            TraceStore = traceStore,
            Budget = budget ?? new Budget { MaxRuns = 200 },
            Dispatcher = resources.TryGet<MemoryStore>(),
        };
        return effectiveFlow.BuildApplication(config);
    }

    /// <summary>Convenience factory: resources plus application for one user.</summary>
    public static Application BuildApplication(
        ILLMProvider? provider = null,
        string user = "admin1",
        string? memoryDir = null,
        ITraceStore? traceStore = null,
        Budget? budget = null,
        GuardrailAction onViolation = GuardrailAction.Block)
    {
        var resources = DevOpsResources.Build(provider, user, memoryDir, onViolation);
        return BuildApplication(resources, traceStore, budget);
    }

    /// <summary>Builds the full HITL tool-agent flow.</summary>
    public static Flow BuildAgentFlow(ILLMProvider provider, RuntimeResources? resources = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var k8sTools = LLMTools.FromObject(new DevOpsK8sTools(
            resources?.TryGet<IK8sClient>() ?? new FakeK8sClient()));
        var gitlabTools = LLMTools.FromObject(new DevOpsGitLabTools(
            resources?.TryGet<IGitLabClient>() ?? new FakeGitLabClient()));
        var ansibleTools = LLMTools.FromObject(new DevOpsAnsibleTools(
            resources?.TryGet<IAnsibleClient>() ?? new FakeAnsibleClient()));
        Flow flow;
        Port<K8sProblem> k8s;
        Port<GitlabProblem> gitlab;
        Port<AnsibleProblem> ansible;
        flow = BuildRouting(out k8s, out gitlab, out ansible);
        var k8sAgent = flow.AddToolAgent("k8s", k8s, k8sTools, goal: DevOpsToolAgentOptions.K8sGoal,
            options: DevOpsToolAgentOptions.Create(provider, DevOpsPrompts.K8sSystem));
        var gitlabAgent = flow.AddToolAgent("gitlab", gitlab, gitlabTools, goal: DevOpsToolAgentOptions.GitlabGoal,
            options: DevOpsToolAgentOptions.Create(provider, DevOpsPrompts.GitLabSystem));
        var ansibleAgent = flow.AddToolAgent("ansible", ansible, ansibleTools, goal: DevOpsToolAgentOptions.AnsibleGoal,
            options: DevOpsToolAgentOptions.Create(provider, DevOpsPrompts.AnsibleSystem));
        var k8sReport = flow.Node<K8sReport>(
            "k8s:report",
            DevOpsReportSteps.BuildK8s,
            Inputs.Of(("problem", k8s.Readonly()), ("reply", k8sAgent)));
        var gitlabReport = flow.Node<GitlabReport>(
            "gitlab:report",
            DevOpsReportSteps.BuildGitlab,
            Inputs.Of(("problem", gitlab.Readonly()), ("reply", gitlabAgent)));
        var ansibleReport = flow.Node<AnsibleReport>(
            "ansible:report",
            DevOpsReportSteps.BuildAnsible,
            Inputs.Of(("problem", ansible.Readonly()), ("reply", ansibleAgent)));
        FinishFlow(flow, k8sReport, gitlabReport, ansibleReport);
        return flow;
    }

    /// <summary>Builds the deterministic fallback flow (no LLM required).</summary>
    public static Flow BuildFallbackFlow()
    {
        var flow = BuildRouting(out var k8s, out var gitlab, out var ansible);
        var k8sReport = flow.Node<K8sReport>(
            "k8s:report",
            DevOpsInvestigationSteps.InvestigateK8s,
            Inputs.Of(("problem", k8s)));
        var gitlabReport = flow.Node<GitlabReport>(
            "gitlab:report",
            DevOpsInvestigationSteps.InvestigateGitLab,
            Inputs.Of(("problem", gitlab)));
        var ansibleReport = flow.Node<AnsibleReport>(
            "ansible:report",
            DevOpsInvestigationSteps.InvestigateAnsible,
            Inputs.Of(("problem", ansible)));
        FinishFlow(flow, k8sReport, gitlabReport, ansibleReport);
        return flow;
    }

    /// <summary>Builds the routing-only flow (used by online evaluation).</summary>
    public static Flow BuildRouteFlow()
    {
        var flow = BuildRouting(out _, out _, out _);
        return flow;
    }

    private static Flow BuildRouting(
        out Port<K8sProblem> k8s,
        out Port<GitlabProblem> gitlab,
        out Port<AnsibleProblem> ansible)
    {
        var flow = new Flow("devops");
        var msg = flow.Input<UserMsg>();
        var route = flow.Node<IRouteResult>("route", DevOpsRouteStep.Run, Inputs.Of(("msg", msg)));
        k8s = route.Created.Case<K8sProblem>();
        gitlab = route.Created.Case<GitlabProblem>();
        ansible = route.Created.Case<AnsibleProblem>();
        flow.Output(route.Created.Case<ChatReply>());
        return flow;
    }

    private static void FinishFlow(
        Flow flow,
        NodeHandle<K8sReport> k8sReport,
        NodeHandle<GitlabReport> gitlabReport,
        NodeHandle<AnsibleReport> ansibleReport)
    {
        var reports = flow.AnyOf(k8sReport.Created, gitlabReport.Created, ansibleReport.Created);
        var render = flow.Node<ChatReply>(
            "render",
            DevOpsRenderStep.Run,
            Inputs.Of(("report", reports)));
        flow.Output(render);
        flow.Node<MemoryWritePayload>(
            "memory",
            DevOpsMemoryStep.Run,
            Inputs.Of(("report", reports)),
            priority: 10);
    }
}
