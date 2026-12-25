using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace Reactifact;

internal sealed partial class Runtime
{
    // ------------------------------------------------------------- patches

    private static Patch BuildPatch(NodeExecution execution, Context snapshot, RuntimeResources resources)
    {
        var node = execution.Item.Node;
        var output = execution.Output!;
        var inputs = execution.Item.Inputs;
        var patch = new Patch { Author = node.Name };
        foreach (var id in inputs.ArtifactIds.Distinct(StringComparer.Ordinal))
        {
            patch.Reads.Add(id);
        }
        var produced = new List<string>();
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        var createdByOutput = new List<string>();

        foreach (var operation in execution.Effects!.Operations)
        {
            switch (operation)
            {
                case CreateOperation create:
                    if (!create.Unconstrained)
                    {
                        ValidateType(node, create.Data.GetType());
                    }
                    produced.Add(create.Id);
                    break;
                case UpdateOperation update:
                    if (!update.Unconstrained)
                    {
                        ValidateType(node, update.Data.GetType());
                    }
                    produced.Add(update.Id);
                    break;
                case DeleteOperation delete:
                    deleted.Add(delete.Id);
                    break;
            }
            patch.Operations.Add(operation);
        }

        switch (output.Kind)
        {
            case NodeOutputKind.None:
                break;
            case NodeOutputKind.Create:
                {
                    var data = output.Payload!;
                    ValidateType(node, data.GetType());
                    var id = output.ExplicitId ?? ReturnId(execution.Item.Trigger, resources, data);
                    patch.Operations.Add(new CreateOperation(id, data));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Update:
                {
                    var data = output.Payload!;
                    ValidateType(node, data.GetType());
                    var id = output.ExplicitId ?? throw new InvalidOperationException(
                        $"node '{node.Name}': Updated output requires an artifact id");
                    patch.Operations.Add(new UpdateOperation(id, data, output.ExpectedVersion));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Human:
                {
                    var question = output.Question!;
                    var id = output.ExplicitId ?? ReturnId(execution.Item.Trigger, resources, question);
                    patch.Operations.Add(new CreateOperation(id, question));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Delete:
                {
                    var id = output.ExplicitId ?? throw new InvalidOperationException(
                        $"node '{node.Name}': Deleted output requires an artifact id");
                    patch.Operations.Add(new DeleteOperation(id));
                    deleted.Add(id);
                    break;
                }
            case NodeOutputKind.Outbox:
                {
                    var action = output.Action!;
                    var id = output.ExplicitId ?? $"action:{action.IdempotencyKey}";
                    if (snapshot.Get(id) is null)
                    {
                        patch.Operations.Add(new CreateOperation(id, action));
                        produced.Add(id);
                        createdByOutput.Add(id);
                    }
                    break;
                }
        }

        foreach (var id in createdByOutput)
        {
            foreach (var link in output.Links)
            {
                if (link.TargetId != id)
                {
                    patch.Operations.Add(new LinkOperation(id, link.Relation, link.TargetId));
                }
            }
        }

        if (node.Provenance is { } relation)
        {
            foreach (var producedId in produced)
            {
                if (deleted.Contains(producedId))
                {
                    continue;
                }
                foreach (var binding in node.Bindings.Where(b => b.Value.IsTrigger))
                {
                    foreach (var input in inputs.All(binding.Key))
                    {
                        if (input.Id == producedId)
                        {
                            continue;
                        }
                        patch.Operations.Add(new LinkOperation(producedId, relation, input.Id));
                    }
                }
            }
        }
        return patch;
    }

    private static void EnforceAuthorization(Patch patch, RuntimeResources resources, Context context)
    {
        if (resources.Authorizer is null)
        {
            return;
        }
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.Security");
        try
        {
            foreach (var operation in patch.Operations)
            {
                switch (operation)
                {
                    case CreateOperation create:
                        resources.RequireAuthorized("create", create.Data.GetType().Name);
                        break;
                    case UpdateOperation update:
                        resources.RequireAuthorized("update", update.Data.GetType().Name);
                        break;
                    case DeleteOperation delete:
                        var existing = context.Get(delete.Id);
                        resources.RequireAuthorized("delete", existing?.DataType.Name ?? "artifact");
                        break;
                }
            }
        }
        catch (AuthorizationError ex)
        {
            logger.LogWarning(
                "authorization denied action={Action} resource={Resource} principal={Principal}",
                ex.Action, ex.Resource, ex.Principal?.Id ?? "anonymous");
            throw;
        }
    }

    private static Patch ApplyGuardrails(Patch patch, GuardrailPolicy? policy, Context context,
        RuntimeResources resources)
    {
        if (policy is null)
        {
            return patch;
        }
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.Security");
        for (var index = 0; index < patch.Operations.Count; index++)
        {
            var operation = patch.Operations[index];
            object data;
            if (operation is CreateOperation create)
            {
                data = create.Data;
            }
            else if (operation is UpdateOperation update)
            {
                data = update.Data;
            }
            else
            {
                continue;
            }
            var decision = policy.Evaluate(data, context);
            if (decision.Action == GuardrailAction.Allow)
            {
                continue;
            }
            if (decision.Action == GuardrailAction.Redact)
            {
                logger.LogDebug(
                    "guardrail redacted guardrail={Guardrail} artifact_type={ArtifactType}",
                    decision.Guardrail, data.GetType().Name);
                if (decision.Data is not null)
                {
                    patch.Operations[index] = operation switch
                    {
                        CreateOperation createOp => createOp with { Data = decision.Data },
                        UpdateOperation updateOp => updateOp with { Data = decision.Data },
                        _ => operation,
                    };
                }
                continue;
            }
            if (decision.Action == GuardrailAction.Flag)
            {
                logger.LogWarning(
                    "guardrail flagged guardrail={Guardrail} artifact_type={ArtifactType} reason={Reason}",
                    decision.Guardrail, data.GetType().Name, decision.Reason);
                continue;
            }
            logger.LogWarning(
                "guardrail blocked guardrail={Guardrail} artifact_type={ArtifactType} reason={Reason}",
                decision.Guardrail, data.GetType().Name, decision.Reason);
            throw new GuardrailViolation(
                string.IsNullOrEmpty(decision.Guardrail) ? "guardrail" : decision.Guardrail,
                decision.Reason,
                data.GetType().Name);
        }
        return patch;
    }

    private static Patch ApplyExpectations(
        NodeExecution execution,
        Patch patch,
        Context context,
        TurnState state,
        ILogger logger)
    {
        var node = execution.Item.Node;
        if (node.Expectations.Count == 0)
        {
            return patch;
        }
        var produced = new List<(string Id, object Data)>();
        foreach (var operation in patch.Operations)
        {
            if (operation is CreateOperation create && create.Data is not ExpectationResult)
            {
                produced.Add((create.Id, create.Data));
            }
            else if (operation is UpdateOperation update && update.Data is not ExpectationResult)
            {
                produced.Add((update.Id, update.Data));
            }
        }
        foreach (var expectation in node.Expectations)
        {
            foreach (var (artifactId, data) in produced)
            {
                var existing = context.Get(artifactId);
                var version = existing is null ? 1 : existing.Version + 1;
                var result = Expectations.Evaluate(
                    expectation,
                    data,
                    artifactId,
                    data.GetType().Name,
                    version,
                    node.ExpectationManifestSha256);
                if (result is null || result.Passed)
                {
                    continue;
                }
                var action = node.OnExpectationViolation == ExpectationAction.Block ? "block" : "flag";
                logger.LogWarning(
                    "expectation failed node={Node} expectation_id={ExpectationId} artifact_id={ArtifactId} action={Action} message={Message}",
                    node.Name, result.ExpectationId, result.ArtifactId, action, result.Message);
                state.Trace?.AddDecision(new TraceDecision
                {
                    Kind = "expectation_failed",
                    Agent = node.Name,
                    Step = node.Name,
                    Reason = result.Message,
                    Detail = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["expectation_id"] = result.ExpectationId,
                        ["artifact_id"] = result.ArtifactId,
                        ["artifact_type"] = result.ArtifactType,
                        ["op"] = Expectations.ToWireValue(result.Op),
                        ["field"] = result.Field,
                        ["action"] = action,
                        ["manifest_sha256"] = result.ManifestSha256,
                    },
                });
                if (node.OnExpectationViolation == ExpectationAction.Block)
                {
                    throw new ExpectationViolation(result);
                }
                var resultId = $"expectation-result:{node.Name}:{result.ExpectationId}:{result.ArtifactId}:{result.ArtifactVersion}";
                if (context.Get(resultId) is null &&
                    !patch.Operations.OfType<CreateOperation>().Any(op => op.Id == resultId))
                {
                    patch.Operations.Add(new CreateOperation(resultId, result));
                }
            }
        }
        return patch;
    }

    private static NodeExecution WithError(NodeExecution execution, Exception error) => new()
    {
        Item = execution.Item,
        Context = execution.Context,
        Output = execution.Output,
        Effects = execution.Effects,
        Error = error,
        StartedAt = execution.StartedAt,
        Duration = execution.Duration,
    };

    private static void ValidateType(CompiledNode node, Type dataType)
    {
        if (dataType == typeof(PendingQuestion) || dataType == typeof(Deletion) ||
            dataType == typeof(PendingAction))
        {
            return;
        }
        if (node.OutputType.IsAssignableFrom(dataType))
        {
            return;
        }
        throw new InvalidOperationException(
            $"node '{node.Name}' produces {node.OutputType.Name}, but returned {dataType.Name}");
    }

}
