using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>
/// Assembly of the DevOps flow: router → three specialist tool agents (or
/// deterministic fallback specialists) → report render + post-commit memory.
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
        var k8sAgent = flow.AddToolAgent("k8s", k8s, k8sTools, goal: K8sGoal,
            options: AgentOptions(provider, DevOpsPrompts.K8sSystem));
        var gitlabAgent = flow.AddToolAgent("gitlab", gitlab, gitlabTools, goal: GitlabGoal,
            options: AgentOptions(provider, DevOpsPrompts.GitLabSystem));
        var ansibleAgent = flow.AddToolAgent("ansible", ansible, ansibleTools, goal: AnsibleGoal,
            options: AgentOptions(provider, DevOpsPrompts.AnsibleSystem));
        var k8sReport = flow.Node<K8sReport>(
            "k8s:report",
            BuildK8sReportStep,
            Inputs.Of(("problem", k8s.Readonly()), ("reply", k8sAgent)));
        var gitlabReport = flow.Node<GitlabReport>(
            "gitlab:report",
            BuildGitlabReportStep,
            Inputs.Of(("problem", gitlab.Readonly()), ("reply", gitlabAgent)));
        var ansibleReport = flow.Node<AnsibleReport>(
            "ansible:report",
            BuildAnsibleReportStep,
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
            InvestigateK8sStep,
            Inputs.Of(("problem", k8s)));
        var gitlabReport = flow.Node<GitlabReport>(
            "gitlab:report",
            InvestigateGitLabStep,
            Inputs.Of(("problem", gitlab)));
        var ansibleReport = flow.Node<AnsibleReport>(
            "ansible:report",
            InvestigateAnsibleStep,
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
        var route = flow.Node<IRouteResult>("route", RouteStep, Inputs.Of(("msg", msg)));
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
            RenderStep,
            Inputs.Of(("report", reports)));
        flow.Output(render);
        flow.Node<MemoryWritePayload>(
            "memory",
            MemoryStep,
            Inputs.Of(("report", reports)),
            priority: 10);
    }

    [Node]
    private static K8sReport BuildK8sReportStep(Artifact<K8sProblem> problem, Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildK8sReport(problem.Data, reply.Data);

    [Node]
    private static GitlabReport BuildGitlabReportStep(Artifact<GitlabProblem> problem,
        Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildGitlabReport(problem.Data, reply.Data);

    [Node]
    private static AnsibleReport BuildAnsibleReportStep(Artifact<AnsibleProblem> problem,
        Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildAnsibleReport(problem.Data, reply.Data);

    [Node]
    private static async Task<K8sReport> InvestigateK8sStep(
        K8sProblem problem,
        RuntimeResources resources,
        CancellationToken cancellationToken,
        NodeContext<K8sReport> ctx) =>
        await DevOpsDomain.InvestigateK8sAsync(
            problem,
            resources.Require<IK8sClient>(),
            cancellationToken,
            ctx.AsProgress(ProgressKind.Agent)).ConfigureAwait(false);

    [Node]
    private static async Task<GitlabReport> InvestigateGitLabStep(
        GitlabProblem problem,
        RuntimeResources resources,
        CancellationToken cancellationToken,
        NodeContext<GitlabReport> ctx) =>
        await DevOpsDomain.InvestigateGitLabAsync(
            problem,
            resources.Require<IGitLabClient>(),
            cancellationToken,
            ctx.AsProgress(ProgressKind.Agent)).ConfigureAwait(false);

    [Node]
    private static async Task<AnsibleReport> InvestigateAnsibleStep(
        AnsibleProblem problem,
        RuntimeResources resources,
        CancellationToken cancellationToken,
        NodeContext<AnsibleReport> ctx) =>
        await DevOpsDomain.InvestigateAnsibleAsync(
            problem,
            resources.Require<IAnsibleClient>(),
            cancellationToken,
            ctx.AsProgress(ProgressKind.Agent)).ConfigureAwait(false);

    [Node]
    private static ChatReply RenderStep(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        IArtifact report)
    {
        var artifact = trigger is null ? report : context.Get(trigger.ArtifactId) ?? report;
        var domainReport = artifact.Data as IDomainReport;
        return domainReport is null
            ? new ChatReply("", DevOpsPrompts.CouldNotDecide)
            : new ChatReply(domainReport.QueryId, domainReport.Text);
    }

    [Node]
    private static NodeOutput<MemoryWritePayload> MemoryStep(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        IArtifact report,
        RuntimeResources resources)
    {
        var artifact = trigger is null ? report : context.Get(trigger.ArtifactId) ?? report;
        if (artifact.Data is not IDomainReport domainReport)
        {
            return NodeOutput<MemoryWritePayload>.None;
        }
        var store = resources.TryGet<MemoryStore>();
        if (store is null || string.IsNullOrWhiteSpace(domainReport.Text) || domainReport.Text.Length == 0)
        {
            return NodeOutput<MemoryWritePayload>.None;
        }
        var user = string.IsNullOrEmpty(domainReport.QueryId) ? null : context.Get<UserMsg>(domainReport.QueryId)?.Data;
        var system = artifact.DataType.Name.Replace("Report", "", StringComparison.Ordinal).ToLowerInvariant();
        var key = $"report:{artifact.Id}";
        var text = domainReport.Text.Length > 800 ? domainReport.Text[..800] : domainReport.Text;
        var payload = new MemoryWritePayload
        {
            Key = key,
            Text = text,
            Kind = "summary",
            Tags = new Dictionary<string, string> { ["kind"] = "report", ["system"] = system },
            TtlSeconds = 90 * 24 * 3600,
            SourceSession = user?.SessionId ?? "",
            SourceArtifact = artifact.Id,
            SourceVersion = artifact.Version,
            DataType = ArtifactTypes.IdOf(artifact.DataType),
        };
        return NodeOutput<MemoryWritePayload>.Outbox(
            payload,
            "memory:" + key,
            MemoryStore.MemoryAction,
            "action:memory:" + key);
    }

    private static string K8sGoal(K8sProblem problem) => problem.Text;

    private static string GitlabGoal(GitlabProblem problem) => problem.Text;

    private static string AnsibleGoal(AnsibleProblem problem) => problem.Text;

    private static string FormatResumeAnnounce(string answer) => $"Accepted: «{answer}». Checking…";

    private static ToolAgentOptions AgentOptions(ILLMProvider provider, string systemPrompt) => new()
    {
        Provider = provider,
        SystemPrompt = systemPrompt,
        MaxIterations = 4,
        MaxToolCalls = 12,
        Hitl = true,
        MaxAsks = 1,
        ResumeAnnounce = FormatResumeAnnounce,
    };

    [Node]
    private static async Task<IRouteResult> RouteStep(
        Artifact<UserMsg> msg,
        Access access,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        progress.Report("Parsing the question…", ProgressKind.Agent);
        var memoryText = "";
        if (resources.TryGet<MemoryStore>() is { } memory)
        {
            try
            {
                var hits = await memory.SearchAsync(
                    msg.Data.Text,
                    k: 3,
                    tags: new Dictionary<string, string> { ["kind"] = "report" }).ConfigureAwait(false);
                memoryText = string.Join("\n", hits.Where(hit => hit.Score > 0).Select(hit => hit.Record.Text));
            }
            catch (Exception)
            {
                // Recall is an enhancement; a broken backend must not take routing down.
            }
        }
        var provider = resources.TryGet<ILLMProvider>();
        var target = await DevOpsRouter.RouteTargetAsync(provider, msg.Data.Text, memoryText, cancellationToken)
            .ConfigureAwait(false);
        if (target != "none" && !access.Can("run", target))
        {
            return new ChatReply(msg.Id,
                $"Access denied: this user may not run the '{target}' agent. Ask an admin for the required capability.",
                "denied");
        }
        return target switch
        {
            "k8s" => new K8sProblem(msg.Data.Text, msg.Id),
            "gitlab" => new GitlabProblem(msg.Data.Text, msg.Id),
            "ansible" => new AnsibleProblem(msg.Data.Text, msg.Id),
            _ => new ChatReply(msg.Id, DevOpsPrompts.HelpText),
        };
    }
}
