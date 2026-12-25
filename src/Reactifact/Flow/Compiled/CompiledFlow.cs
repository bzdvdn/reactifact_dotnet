using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>An immutable, validated snapshot of a flow definition.</summary>
public sealed class CompiledFlow
{
    private readonly Flow _definition;
    private readonly List<CompiledNode> _nodes;
    private readonly List<CompiledStage> _stages;
    private readonly IReadOnlyList<string> _expectationErrors;

    internal CompiledFlow(Flow definition)
    {
        _definition = definition;
        _nodes = [];
        _stages = [];
        var specs = definition.FlatNodes
            .Concat(definition.StageBuilders.SelectMany(stage => stage.Nodes))
            .ToArray();
        ExpectationManifest = Expectations.BuildManifest(
            specs.SelectMany(spec => spec.Expectations), out var expectationErrors);
        _expectationErrors = expectationErrors;
        var manifestSha = ExpectationManifest.Expectations.Count > 0
            ? ExpectationManifest.ManifestSha256
            : "";
        if (definition.StageBuilders.Any(s => s.Nodes.Count > 0))
        {
            foreach (var stage in definition.StageBuilders)
            {
                var nodes = stage.Nodes.Select(spec => new CompiledNode(spec, manifestSha)).ToList();
                _stages.Add(new CompiledStage(stage.Name, stage.Reopen, stage.Wake, nodes));
                _nodes.AddRange(nodes);
            }
        }
        else
        {
            _nodes.AddRange(definition.FlatNodes.Select(spec => new CompiledNode(spec, manifestSha)));
        }
    }

    /// <summary>The flow name.</summary>
    public string Name => _definition.Name;

    /// <summary>Content-addressed manifest of the expectations attached to this flow's nodes.</summary>
    public ExpectationManifest ExpectationManifest { get; }

    /// <summary>The authoring flow this snapshot was compiled from.</summary>
    public Flow Definition => _definition;

    /// <summary>True when the flow is organized into stages.</summary>
    public bool HasStages => _stages.Count > 0;

    /// <summary>Distinct CLR types declared as flow inputs, in declaration order.</summary>
    public IReadOnlyList<Type> InputTypes => Inputs.Select(port => port.ArtifactType).Distinct().ToArray();

    internal IReadOnlyList<CompiledNode> Nodes => _nodes;

    internal IReadOnlyList<CompiledStage> Stages => _stages;

    internal IReadOnlyList<Port> Inputs => _definition.Inputs;

    internal IReadOnlyList<Port> Outputs => _definition.Outputs;

    /// <summary>Returns static validation errors of the compiled graph.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        errors.AddRange(_expectationErrors);
        if (_nodes.Count == 0)
        {
            errors.Add("flow has no nodes");
        }
        if (_definition.FlatNodes.Count > 0 && _definition.StageBuilders.Any(s => s.Nodes.Count > 0))
        {
            errors.Add("flat and staged nodes cannot be mixed in one flow");
        }
        foreach (var stage in _definition.StageBuilders)
        {
            if (stage.Nodes.Count == 0)
            {
                errors.Add($"stage '{stage.Name}' has no nodes");
            }
        }

        var duplicates = _nodes.GroupBy(n => n.Name, StringComparer.Ordinal).Where(g => g.Count() > 1);
        foreach (var group in duplicates)
        {
            errors.Add($"duplicate node name '{group.Key}'");
        }

        foreach (var node in _nodes)
        {
            if (node.Bindings.Count == 0)
            {
                errors.Add($"node '{node.Name}' has no input bindings");
                continue;
            }
            if (!node.Bindings.Any(b => b.Value.IsTrigger))
            {
                errors.Add($"node '{node.Name}' has no wake trigger (all bindings are read-only)");
            }
            var boundPorts = new HashSet<Port>(
                node.Bindings.Select(binding => binding.Value),
                ReferenceEqualityComparer.Instance);
            var checkedGroups = new HashSet<JoinGroup>(ReferenceEqualityComparer.Instance);
            foreach (var binding in node.Bindings)
            {
                if (binding.Value.State.Join is not { } group || !checkedGroups.Add(group))
                {
                    continue;
                }
                foreach (var member in group.Members)
                {
                    if (!boundPorts.Contains(member.Port))
                    {
                        errors.Add(
                            $"node '{node.Name}': join group {group.Id} must bind all member ports; " +
                            $"missing {TypeName(member.Port.State.ArtifactType)}");
                    }
                }
            }
        }

        var outputs = _definition.Outputs;
        if (outputs.Count == 0)
        {
            errors.Add("flow has no output");
        }
        var nodeNames = _nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var output in outputs)
        {
            if (!ReferenceEquals(output.State.Flow, _definition))
            {
                errors.Add("output port belongs to another flow");
            }
            if (output.State.SourceNode is not null && !nodeNames.Contains(output.State.SourceNode))
            {
                errors.Add($"output references unknown node '{output.State.SourceNode}'");
            }
            if (output.State.SourceNode is null && !output.State.IsInput)
            {
                errors.Add("output port is not connected to a node");
            }
        }
        return errors;
    }

    /// <summary>Returns non-fatal static validation warnings of the compiled graph.</summary>
    public IReadOnlyList<FlowValidationIssue> Warnings()
    {
        var producers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var node in _nodes)
        {
            var typeId = ArtifactTypes.IdOf(node.OutputType);
            if (!producers.TryGetValue(typeId, out var names))
            {
                names = [];
                producers[typeId] = names;
            }
            if (!names.Contains(node.Name, StringComparer.Ordinal))
            {
                names.Add(node.Name);
            }
        }
        var warnings = new List<FlowValidationIssue>();
        var reported = new HashSet<(string Node, string TypeId)>();
        foreach (var node in _nodes)
        {
            foreach (var binding in node.Bindings)
            {
                if (binding.Value.State.Join is not { } group)
                {
                    continue;
                }
                foreach (var member in group.Members)
                {
                    var artifactType = member.Port.State.ArtifactType;
                    var typeId = ArtifactTypes.IdOf(artifactType);
                    if (!producers.TryGetValue(typeId, out var declared) || declared.Count <= 1)
                    {
                        continue;
                    }
                    if (!reported.Add((node.Name, typeId)))
                    {
                        continue;
                    }
                    var ordered = declared.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                    warnings.Add(new FlowValidationIssue(
                        "warning",
                        "join_multiple_producers",
                        $"node '{node.Name}' joins '{ArtifactTypes.IdOf(artifactType)}', which has multiple " +
                        $"declared producers ({string.Join(", ", ordered)}); ensure one artifact per key/type " +
                        "or set an explicit join duplicate policy",
                        node.Name,
                        artifactType.Name));
                }
            }
        }
        return warnings;
    }

    /// <summary>Validates the compiled graph and wraps it into a runnable application.</summary>
    /// <exception cref="FlowValidationException">The flow has static wiring errors.</exception>
    public Application CreateApplication(RunConfig? config = null)
    {
        var errors = Validate();
        if (errors.Count > 0)
        {
            throw new FlowValidationException(errors);
        }
        return new Application(this, config);
    }

    /// <summary>Derives the static wiring contract from the compiled graph.</summary>
    public WiringReport Wiring()
    {
        var inputs = Inputs
            .Select(port => new InputWiring(ArtifactTypes.IdOf(port.ArtifactType), port.State.Name))
            .ToArray();
        var outputs = Outputs
            .Select(port => new OutputWiring(ArtifactTypes.IdOf(port.ArtifactType), port.State.SourceNode))
            .ToArray();
        var nodes = _nodes
            .Select(node => new NodeWiring(
                node.Name,
                ArtifactTypes.IdOf(node.OutputType),
                node.Stage?.Name,
                node.Priority,
                node.Provenance,
                node.Bindings.Select(binding => new BindingWiring(
                    binding.Key,
                    ArtifactTypes.IdOf(binding.Value.State.ArtifactType),
                    binding.Value.State.Event,
                    binding.Value.State.IsTrigger,
                    binding.Value.State.IsOptional,
                    binding.Value.State.IsMany,
                    binding.Value.State.IsDebounced,
                    binding.Value.State.IncludeSubclasses)
                {
                    AnyOfTypes = binding.Value.State.AnyOfPorts?
                        .Select(port => ArtifactTypes.IdOf(port.ArtifactType))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray() ?? [],
                    JoinGroup = binding.Value.State.Join?.Id,
                    Unscoped = binding.Value.State.IsUnscoped,
                }).ToArray(),
                node.Scope?.ToString()))
            .ToArray();
        var stages = _stages
            .Select(stage => new StageWiring(
                stage.Name,
                stage.Wake,
                stage.Reopen,
                stage.Nodes.Select(node => node.Name).ToArray()))
            .ToArray();
        var edges = new List<EdgeWiring>();
        foreach (var node in _nodes)
        {
            foreach (var binding in node.Bindings.Where(binding => binding.Value.State.IsTrigger))
            {
                foreach (var leaf in TriggerLeaves(binding.Value))
                {
                    edges.Add(new EdgeWiring(
                        leaf.State.SourceNode,
                        ArtifactTypes.IdOf(leaf.State.ArtifactType),
                        node.Name,
                        binding.Key,
                        leaf.State.Event));
                }
            }
        }
        return new WiringReport(Name, inputs, outputs, nodes, stages, edges);
    }

    /// <summary>Serializes the static wiring contract as JSON.</summary>
    public string WiringJson() => JsonSerializer.Serialize(Wiring(), JsonDefaults.Options);

    /// <summary>Renders a readable description of the graph: inputs, nodes, stages and outputs.</summary>
    public string Describe()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Flow '{Name}'");
        foreach (var input in Inputs)
        {
            builder.AppendLine($"  input {TypeName(input.ArtifactType)}");
        }
        var flat = _nodes.Where(n => n.Stage is null).ToList();
        foreach (var node in flat)
        {
            builder.AppendLine($"  node {DescribeNode(node)}");
        }
        foreach (var stage in _stages)
        {
            builder.AppendLine(
                $"  stage {stage.Name} [wake={stage.Wake.ToString().ToLowerInvariant()}, " +
                $"reopen={stage.Reopen.ToString().ToLowerInvariant()}]");
            foreach (var node in stage.Nodes)
            {
                builder.AppendLine($"    node {DescribeNode(node)}");
            }
        }
        foreach (var output in Outputs)
        {
            builder.AppendLine($"  output {TypeName(output.ArtifactType)}");
        }
        return builder.ToString().TrimEnd();
    }

    /// <summary>Renders a Mermaid flowchart of the graph.</summary>
    public string Mermaid()
    {
        static string Id(string prefix, string raw) =>
            prefix + "_" + new string(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

        var builder = new StringBuilder();
        builder.AppendLine("flowchart LR");
        var inputs = Inputs.GroupBy(p => p.ArtifactType).Select(g => g.First()).ToList();
        foreach (var input in inputs)
        {
            var name = TypeName(input.ArtifactType);
            builder.AppendLine("  " + Id("in", name) + "([\"" + name + "\"])");
        }
        foreach (var node in _nodes)
        {
            builder.AppendLine("  " + Id("node", node.Name) + "[\"" + node.Name + "\"]");
        }
        foreach (var node in _nodes)
        {
            foreach (var binding in node.Bindings.Where(b => b.Value.IsTrigger))
            {
                foreach (var leaf in TriggerLeaves(binding.Value))
                {
                    var source = leaf.State.SourceNode is { } sourceNode
                        ? Id("node", sourceNode)
                        : Id("in", TypeName(leaf.ArtifactType));
                    builder.AppendLine($"  {source} --> {Id("node", node.Name)}");
                }
            }
        }
        foreach (var output in Outputs)
        {
            var name = TypeName(output.ArtifactType);
            var source = output.State.SourceNode is { } sourceNode
                ? Id("node", sourceNode)
                : Id("in", name);
            builder.AppendLine("  " + source + " --> " + Id("out", name) + "([\"" + name + "\"])");
        }
        return builder.ToString().TrimEnd();
    }

    private static IEnumerable<Port> TriggerLeaves(Port port) =>
        port.State.AnyOfPorts is { } leaves ? leaves.SelectMany(TriggerLeaves) : [port];

    private static string DescribeNode(CompiledNode node)
    {
        var reads = node.Bindings.Count == 0
            ? "-"
            : string.Join(", ", node.Bindings.Select(b => $"{b.Key}: {TypeName(b.Value.ArtifactType)}"));
        return $"{node.Name}: {reads} -> {TypeName(node.OutputType)}";
    }

    private static string TypeName(Type type)
    {
        if (type.IsGenericType)
        {
            var name = type.Name[..type.Name.IndexOf('`')];
            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
        }
        return type.Name;
    }
}
