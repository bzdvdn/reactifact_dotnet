using Reactifact;

namespace Reactifact.DevOps;

/// <summary>Git-style branch/merge demo: parallel investigations, merges and conflict resolution.</summary>
public static class DevOpsBranchesDemo
{
    /// <summary>Runs the reactive, clean-merge and conflict walkthroughs.</summary>
    public static async Task<int> RunAsync(TextWriter? output = null)
    {
        output ??= Console.Out;
        var reactiveStore = new InMemoryTraceStore();
        await output.WriteLineAsync("reactive fan-in (no branches):").ConfigureAwait(false);
        var reactive = await ReactiveScenarioAsync(reactiveStore).ConfigureAwait(false);
        var reactiveReply = reactive.Latest<ChatReply>();
        if (reactiveReply is not null)
        {
            await output.WriteLineAsync($"  answer: {reactiveReply.Data.Text.Split('\n')[0]} …").ConfigureAwait(false);
            await WriteProvenanceAsync(output, reactive, reactiveReply).ConfigureAwait(false);
        }
        await WriteTraceTreeAsync(output, reactiveStore, "reactive").ConfigureAwait(false);

        var store = new InMemoryTraceStore();
        await output.WriteLineAsync("\nclean merge:").ConfigureAwait(false);
        var (clean, _) = await CleanScenarioAsync(store).ConfigureAwait(false);
        var cleanReply = clean.Latest<ChatReply>();
        if (cleanReply is not null)
        {
            await output.WriteLineAsync("  answer:").ConfigureAwait(false);
            foreach (var line in cleanReply.Data.Text.Split('\n'))
            {
                await output.WriteLineAsync($"    {line}").ConfigureAwait(false);
            }
            var reports = clean.List<K8sReport>().Select(artifact => artifact.Id)
                .Concat(clean.List<GitlabReport>().Select(artifact => artifact.Id))
                .Concat(clean.List<AnsibleReport>().Select(artifact => artifact.Id));
            await output.WriteLineAsync($"  reports: {string.Join(", ", reports)}").ConfigureAwait(false);
            await WriteProvenanceAsync(output, clean, cleanReply).ConfigureAwait(false);
        }
        await output.WriteLineAsync("\nconflicting merge:").ConfigureAwait(false);
        var conflict = ConflictScenario(output);
        await output.WriteLineAsync($"  resolved note: {conflict.Require<Note>("note:1").Data.Text}").ConfigureAwait(false);
        await WriteTraceTreeAsync(output, store, "branch/merge").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Same work in one generation using reactive fan-in.</summary>
    public static async Task<Context> ReactiveScenarioAsync(ITraceStore? store = null)
    {
        var flow = BuildFullFlow();
        var context = new Context();
        context.Create(new UserMsg("checkout is down: k8s, gitlab and ansible please"));
        var result = await RunAsync(context, flow, store, "reactive").ConfigureAwait(false);
        return result.Context;
    }

    /// <summary>Plan on base, investigate on three forks, merge, compose.</summary>
    public static async Task<(Context Context, string BaseRunId)> CleanScenarioAsync(ITraceStore? store = null)
    {
        var context = new Context();
        context.Create(new UserMsg("checkout is down: k8s, gitlab and ansible please"));
        var baseRun = await RunAsync(context, PlanFlow(), store, "plan").ConfigureAwait(false);
        var baseRunId = baseRun.Trace?.Id ?? "";
        var forks = new List<Context>();
        var problems = new (string Name, Type Type, Func<Flow> Flow)[]
        {
            ("k8s", typeof(K8sProblem), InvestigateK8sFlow),
            ("gitlab", typeof(GitlabProblem), InvestigateGitlabFlow),
            ("ansible", typeof(AnsibleProblem), InvestigateAnsibleFlow),
        };
        foreach (var (name, type, flowFactory) in problems)
        {
            var fork = context.Branch();
            var problem = fork.ListAll().Single(artifact => artifact.DataType == type);
            fork.Touch(problem.Id);
            await RunAsync(fork, flowFactory(), store, name, baseRunId).ConfigureAwait(false);
            forks.Add(fork);
        }
        foreach (var fork in forks)
        {
            context = context.Merge(fork);
        }
        context.Create(new MergeSignal());
        var composed = await RunAsync(context, ComposeFlow(), store, "compose", baseRunId).ConfigureAwait(false);
        return (composed.Context, baseRunId);
    }

    /// <summary>Both forks edit the same id: merge conflict, then an explicit policy.</summary>
    public static Context ConflictScenario(TextWriter? output = null)
    {
        var context = new Context();
        context.Create(new Note("base"), "note:1");
        var left = context.Branch();
        var right = context.Branch();
        left.Update("note:1", new Note("left edit"));
        right.Update("note:1", new Note("right edit"));
        context = context.Merge(left, MergePolicy.PreferOther);
        try
        {
            context.Merge(right);
            throw new InvalidOperationException("expected a merge conflict");
        }
        catch (MergeConflictException conflict)
        {
            output?.WriteLine($"  conflict: {conflict.Conflicts[0].ArtifactId} differs between branches");
        }
        var resolvers = new Dictionary<Type, Func<object, object, object>>
        {
            [typeof(Note)] = (mine, theirs) => new Note($"{((Note)mine).Text} + {((Note)theirs).Text}"),
        };
        return context.Merge(right, resolvers);
    }

    private static Flow PlanFlow()
    {
        var flow = new Flow("branch-plan");
        var message = flow.Input<UserMsg>();
        var k8s = flow.Node<K8sProblem>("plan:k8s", PlanK8s, Inputs.Of(("msg", message)));
        var gitlab = flow.Node<GitlabProblem>("plan:gitlab", PlanGitlab, Inputs.Of(("msg", message)));
        var ansible = flow.Node<AnsibleProblem>("plan:ansible", PlanAnsible, Inputs.Of(("msg", message)));
        flow.Output(k8s);
        flow.Output(gitlab);
        flow.Output(ansible);
        return flow;
    }

    private static Flow BuildFullFlow()
    {
        var flow = new Flow("branch");
        var message = flow.Input<UserMsg>();
        var planK8s = flow.Node<K8sProblem>("plan:k8s", PlanK8s, Inputs.Of(("msg", message)));
        var planGitlab = flow.Node<GitlabProblem>("plan:gitlab", PlanGitlab, Inputs.Of(("msg", message)));
        var planAnsible = flow.Node<AnsibleProblem>("plan:ansible", PlanAnsible, Inputs.Of(("msg", message)));
        var k8s = flow.Node<K8sReport>("k8s", StepK8s, Inputs.Of(("problem", planK8s.Created)));
        var gitlab = flow.Node<GitlabReport>("gitlab", StepGitlab, Inputs.Of(("problem", planGitlab.Created)));
        var ansible = flow.Node<AnsibleReport>("ansible", StepAnsible, Inputs.Of(("problem", planAnsible.Created)));
        var (joinedK8s, joinedGitlab, joinedAnsible) = flow.Join(
            k8s.Created, gitlab.Created, ansible.Created,
            static report => report.QueryId, static report => report.QueryId, static report => report.QueryId);
        var signal = flow.Node<MergeSignal>("signal", SignalStep, Inputs.Of(
            ("k8s", joinedK8s), ("gitlab", joinedGitlab), ("ansible", joinedAnsible)));
        var reply = flow.Node<ChatReply>("compose", ComposeStep, Inputs.Of(
            ("_signal", signal.Created),
            ("k8s", k8s.Readonly()),
            ("gitlab", gitlab.Readonly()),
            ("ansible", ansible.Readonly())));
        flow.Output(reply);
        return flow;
    }

    private static Flow InvestigateK8sFlow()
    {
        var flow = new Flow("branch-investigate_k8s");
        var problem = flow.Input<K8sProblem>().Changed();
        flow.Output(flow.Node<K8sReport>("investigate_k8s", StepK8s, Inputs.Of(("problem", problem))));
        return flow;
    }

    private static Flow InvestigateGitlabFlow()
    {
        var flow = new Flow("branch-investigate_gitlab");
        var problem = flow.Input<GitlabProblem>().Changed();
        flow.Output(flow.Node<GitlabReport>("investigate_gitlab", StepGitlab, Inputs.Of(("problem", problem))));
        return flow;
    }

    private static Flow InvestigateAnsibleFlow()
    {
        var flow = new Flow("branch-investigate_ansible");
        var problem = flow.Input<AnsibleProblem>().Changed();
        flow.Output(flow.Node<AnsibleReport>("investigate_ansible", StepAnsible, Inputs.Of(("problem", problem))));
        return flow;
    }

    private static Flow ComposeFlow()
    {
        var flow = new Flow("branch-compose");
        var signal = flow.Input<MergeSignal>();
        var k8s = flow.Input<K8sReport>().Readonly();
        var gitlab = flow.Input<GitlabReport>().Readonly();
        var ansible = flow.Input<AnsibleReport>().Readonly();
        var reply = flow.Node<ChatReply>("compose", ComposeStep,
            Inputs.Of(("_signal", signal), ("k8s", k8s), ("gitlab", gitlab), ("ansible", ansible)));
        flow.Output(reply);
        return flow;
    }

    private static Linked<K8sProblem> PlanK8s(Artifact<UserMsg> msg)
    {
        var qid = QueryId(msg.Data.Text);
        return new Linked<K8sProblem>(new K8sProblem(msg.Data.Text, qid), $"k8s:{qid}");
    }

    private static Linked<GitlabProblem> PlanGitlab(Artifact<UserMsg> msg)
    {
        var qid = QueryId(msg.Data.Text);
        return new Linked<GitlabProblem>(new GitlabProblem(msg.Data.Text, qid), $"gitlab:{qid}");
    }

    private static Linked<AnsibleProblem> PlanAnsible(Artifact<UserMsg> msg)
    {
        var qid = QueryId(msg.Data.Text);
        return new Linked<AnsibleProblem>(new AnsibleProblem(msg.Data.Text, qid), $"ansible:{qid}");
    }

    private static K8sReport StepK8s(Artifact<K8sProblem> problem) =>
        new(problem.Data.QueryId, "k8s: worker-2f1 is OOMKilled; rollout is backing off");

    private static GitlabReport StepGitlab(Artifact<GitlabProblem> problem) =>
        new(problem.Data.QueryId, "gitlab: pipeline #4821 failed on deploy; MR !1842 merged");

    private static AnsibleReport StepAnsible(Artifact<AnsibleProblem> problem) =>
        new(problem.Data.QueryId, "ansible: playbook dry-run failed on one host (role: web)");

    private static MergeSignal SignalStep(
        Artifact<K8sReport> k8s,
        Artifact<GitlabReport> gitlab,
        Artifact<AnsibleReport> ansible)
    {
        _ = (k8s, gitlab, ansible);
        return new MergeSignal();
    }

    private static Linked<ChatReply> ComposeStep(
        Artifact<MergeSignal> _signal,
        Artifact<K8sReport> k8s,
        Artifact<GitlabReport> gitlab,
        Artifact<AnsibleReport> ansible)
    {
        _ = _signal;
        var text = string.Join("\n", k8s.Data.Text, gitlab.Data.Text, ansible.Data.Text);
        var id = $"reply:{k8s.Data.QueryId}";
        return new Linked<ChatReply>(
            new ChatReply(k8s.Data.QueryId, text), id,
            new ProvenanceLink(Relations.SupportedBy, k8s.Id),
            new ProvenanceLink(Relations.SupportedBy, gitlab.Id),
            new ProvenanceLink(Relations.SupportedBy, ansible.Id));
    }

    private static async Task<RunResult> RunAsync(
        Context context,
        Flow flow,
        ITraceStore? store,
        string branch,
        string parent = "")
    {
        var app = flow.BuildApplication(new RunConfig
        {
            Traces = true,
            TraceStore = store,
            Budget = new Budget { MaxRuns = 10 },
        }).WithResourceContext(new ResourceContext
        {
            Request = new Dictionary<string, object?>
            {
                ["branch"] = branch,
                ["parent_run_id"] = parent,
            },
        });
        return await app.RunAsync(context).ConfigureAwait(false);
    }

    private static string QueryId(string text) => "q:" + text[..Math.Min(12, text.Length)];

    private static async Task WriteProvenanceAsync(TextWriter output, Context context, IArtifact artifact)
    {
        await output.WriteLineAsync("  provenance:").ConfigureAwait(false);
        foreach (var step in context.Why(artifact))
        {
            await output.WriteLineAsync($"{new string(' ', step.Depth * 2 + 4)}{step.Relation} {step.Artifact.DataType.Name}")
                .ConfigureAwait(false);
        }
    }

    private static async Task WriteTraceTreeAsync(TextWriter output, ITraceStore store, string title)
    {
        await output.WriteLineAsync($"\n{title} traces (tree):").ConfigureAwait(false);
        var traces = store.List();
        var children = traces.Where(trace => !string.IsNullOrEmpty(trace.ParentRunId))
            .GroupBy(trace => trace.ParentRunId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        foreach (var root in traces.Where(trace => string.IsNullOrEmpty(trace.ParentRunId)))
        {
            await EmitAsync(output, root, children, 0).ConfigureAwait(false);
        }
    }

    private static async Task EmitAsync(
        TextWriter output,
        RunTrace trace,
        IReadOnlyDictionary<string, List<RunTrace>> children,
        int depth)
    {
        var indent = new string(' ', depth * 2);
        await output.WriteLineAsync(
            $"{indent}{trace.Id[..Math.Min(8, trace.Id.Length)]} branch={(string.IsNullOrEmpty(trace.Branch) ? "?" : trace.Branch),-8} outcome={trace.Outcome}")
            .ConfigureAwait(false);
        foreach (var span in trace.Spans)
        {
            var steps = string.Join(", ", span.WriteRefs.Select(reference => reference.Type.Split('.').Last()));
            await output.WriteLineAsync(
                $"{indent}  {span.Node,-14} on {(span.EventArtifactType ?? "-"),-14} → {(steps.Length == 0 ? "-" : steps)}")
                .ConfigureAwait(false);
        }
        if (children.TryGetValue(trace.Id, out var next))
        {
            foreach (var child in next)
            {
                await EmitAsync(output, child, children, depth + 1).ConfigureAwait(false);
            }
        }
    }
}
