using Microsoft.Extensions.DependencyInjection;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>
/// Flow assembly: wraps the domain functions into typed nodes, connects port
/// bindings and wires the client interfaces from DI. Queries and routing live
/// in <see cref="DevOpsDomain"/>, not in this file.
/// </summary>
public static class DevOpsFlow
{
    /// <summary>Builds the ops-assistant flow definition.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("devops-assistant");
        var request = flow.Input<UserRequest>();

        // Pure domain function -> artifact. No I/O here.
        var routed = flow.Node<RoutedProblem>(
            "route",
            ctx =>
            {
                ctx.Progress("Parsing the question…");
                return DevOpsDomain.Route(ctx.Value<UserRequest>(request));
            },
            Inputs.Of(("request", request)));

        // Specialists are selected by the routed Domain; each gets its client via DI.
        var k8s = flow.Node<InvestigationReport>(
            "investigate_k8s",
            async ctx =>
            {
                ctx.Progress("Investigating Kubernetes…", ProgressKind.Agent);
                return await DevOpsDomain.InvestigateK8sAsync(
                    ctx.Value<RoutedProblem>("problem"),
                    ctx.Resources.Require<IK8sClient>(),
                    ctx.CancellationToken);
            },
            Inputs.Of(("problem", routed.Created.Where(problem => problem.Domain == "k8s"))));

        var gitlab = flow.Node<InvestigationReport>(
            "investigate_gitlab",
            async ctx =>
            {
                ctx.Progress("Investigating GitLab pipeline…", ProgressKind.Agent);
                return await DevOpsDomain.InvestigateGitLabAsync(
                    ctx.Value<RoutedProblem>("problem"),
                    ctx.Resources.Require<IGitLabClient>(),
                    ctx.CancellationToken);
            },
            Inputs.Of(("problem", routed.Created.Where(problem => problem.Domain == "gitlab"))));

        var ansible = flow.Node<InvestigationReport>(
            "investigate_ansible",
            async ctx =>
            {
                ctx.Progress("Inspecting Ansible playbook…", ProgressKind.Agent);
                return await DevOpsDomain.InvestigateAnsibleAsync(
                    ctx.Value<RoutedProblem>("problem"),
                    ctx.Resources.Require<IAnsibleClient>(),
                    ctx.CancellationToken);
            },
            Inputs.Of(("problem", routed.Created.Where(problem => problem.Domain == "ansible"))));

        // Any specialist report wakes the reply node.
        var anyReport = flow.AnyOf(k8s, gitlab, ansible);
        var reply = flow.Node<FinalReply>(
            "reply",
            ctx =>
            {
                ctx.Progress("Composing the reply…");
                return DevOpsDomain.FormatReply(ctx.Value<InvestigationReport>("report"));
            },
            Inputs.Of(("report", anyReport)));
        flow.Output(reply);
        return flow;
    }

    /// <summary>Registers the external clients used by the specialists.</summary>
    public static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IK8sClient, FakeK8sClient>();
        services.AddSingleton<IGitLabClient, FakeGitLabClient>();
        services.AddSingleton<IAnsibleClient, FakeAnsibleClient>();
        return services.BuildServiceProvider();
    }

    /// <summary>Compiles the flow into an application with DI services and tracing enabled.</summary>
    public static Application BuildApplication(IServiceProvider services, ITraceStore? traceStore = null) =>
        BuildFlow().BuildApplication(new RunConfig
        {
            Services = services,
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 20 },
        });

    /// <summary>
    /// Builds the LLM-driven DevOps agent: the model chooses tools for k8s,
    /// GitLab and Ansible, and destructive tools pause for human approval via
    /// <c>ToolAgent</c>/<c>PendingQuestion</c>.
    /// </summary>
    public static Application BuildAgentApplication(
        IServiceProvider services,
        ILLMProvider provider,
        ITraceStore? traceStore = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(provider);
        var tools = new List<LLMTool>();
        tools.AddRange(LLMTools.FromObject(new K8sTools(services.GetRequiredService<IK8sClient>())));
        tools.AddRange(LLMTools.FromObject(new GitLabTools(services.GetRequiredService<IGitLabClient>())));
        tools.AddRange(LLMTools.FromObject(new AnsibleTools(services.GetRequiredService<IAnsibleClient>())));
        var flow = new Flow("devops-agent");
        var request = flow.Input<UserRequest>();
        var agent = flow.AddToolAgent(
            "devops",
            request,
            tools,
            goal: value => value.Text,
            options: new ToolAgentOptions
            {
                Provider = provider,
                SystemPrompt =
                    "You are a DevOps SRE assistant. Use kubectl_get, gitlab_pipeline and " +
                    "ansible_last_failure to inspect incidents before answering. " +
                    "Destructive tools such as kubectl_restart need human approval.",
                MaxIterations = 12,
                MaxToolCalls = 12,
                Hitl = true,
            });
        var reply = flow.Node<FinalReply>(
            "reply",
            ctx => new FinalReply(ctx.Value<ToolAgentReply>("reply").Text),
            Inputs.Of(("reply", agent)));
        flow.Output(reply);
        return flow.BuildApplication(new RunConfig
        {
            Services = services,
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 50, MaxIterations = 20 },
        });
    }
}
