using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Reactifact;

internal static class NodeMethodBinder
{
    public static Func<NodeContext<TOut>, Task<NodeOutput<TOut>>> Bind<TOut>(
        string nodeName,
        Delegate compute,
        IReadOnlyDictionary<string, Port>? inputs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeName);
        ArgumentNullException.ThrowIfNull(compute);
        var method = compute.Method;
        if (method.ContainsGenericParameters)
        {
            throw new InvalidOperationException(
                $"node '{nodeName}': node method '{method.Name}' cannot be generic");
        }
        if (method.ReturnParameter.ParameterType.IsByRef)
        {
            throw new InvalidOperationException(
                $"node '{nodeName}': node method '{method.Name}' cannot return by reference");
        }
        var inputKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (inputs is not null)
        {
            foreach (var key in inputs.Keys)
            {
                inputKeys[key] = key;
            }
        }
        var nullability = new NullabilityInfoContext();
        var parameters = method.GetParameters();
        var plans = new ParameterPlan[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            plans[i] = BuildPlan<TOut>(nodeName, method, parameters[i], inputKeys, nullability);
        }
        var returnInfo = BuildReturnInfo<TOut>(nodeName, method);
        var bound = new BoundNodeMethod<TOut>(nodeName, compute, parameters, plans, returnInfo);
        return bound.InvokeAsync;
    }

    private static ParameterPlan BuildPlan<TOut>(
        string nodeName,
        MethodInfo method,
        ParameterInfo parameter,
        IReadOnlyDictionary<string, string> inputKeys,
        NullabilityInfoContext nullability)
    {
        if (parameter.ParameterType.IsByRef || parameter.ParameterType.IsPointer)
        {
            throw new InvalidOperationException(
                $"node '{nodeName}': parameter '{parameter.Name}' of '{method.Name}' cannot be by-ref or a pointer");
        }
        var allowsNull = AllowsNull(parameter, nullability);
        var defaultValue = parameter.HasDefaultValue ? parameter.DefaultValue : null;
        if (defaultValue is DBNull)
        {
            defaultValue = null;
        }
        var fromInput = parameter.GetCustomAttribute<FromInputAttribute>();
        var fromService = parameter.GetCustomAttribute<FromServiceAttribute>();
        if (fromInput is not null)
        {
            if (!inputKeys.TryGetValue(fromInput.Name, out var actual))
            {
                throw new InvalidOperationException(
                    $"node '{nodeName}': parameter '{parameter.Name}' requests input '{fromInput.Name}', " +
                    "but no such binding exists in Inputs.Of(...)");
            }
            return InputPlan(parameter, actual, defaultValue, parameter.HasDefaultValue, allowsNull);
        }
        if (fromService is null && TrySpecialPlan<TOut>(parameter, out var special))
        {
            return special;
        }
        if (fromService is null &&
            !string.IsNullOrEmpty(parameter.Name) &&
            inputKeys.TryGetValue(parameter.Name, out var matched))
        {
            return InputPlan(parameter, matched, defaultValue, parameter.HasDefaultValue, allowsNull);
        }
        if (fromService is null &&
            (parameter.GetCustomAttribute<FromContextAttribute>() is not null ||
             parameter.GetCustomAttribute<UnscopedAttribute>() is not null))
        {
            return ImplicitPlan(parameter, defaultValue, parameter.HasDefaultValue, allowsNull, forceImplicit: true);
        }
        if (fromService is not null)
        {
            return new ParameterPlan(
                ParameterKind.Service,
                parameter,
                null,
                null,
                defaultValue,
                parameter.HasDefaultValue,
                allowsNull);
        }
        // Unbound parameter: Python-style resolution order — registered service
        // first, then implicit typed artifact from the context snapshot.
        return ImplicitPlan(parameter, defaultValue, parameter.HasDefaultValue, allowsNull, forceImplicit: false);
    }

    private static bool TrySpecialPlan<TOut>(ParameterInfo parameter, out ParameterPlan plan)
    {
        var type = parameter.ParameterType;
        if (type == typeof(CancellationToken))
        {
            plan = Special(ParameterKind.CancellationToken, parameter);
            return true;
        }
        if (type == typeof(Progress))
        {
            plan = Special(ParameterKind.Progress, parameter);
            return true;
        }
        if (type == typeof(Outbox))
        {
            plan = Special(ParameterKind.Outbox, parameter);
            return true;
        }
        if (type == typeof(Access))
        {
            plan = Special(ParameterKind.Access, parameter);
            return true;
        }
        if (type == typeof(Changes))
        {
            plan = Special(ParameterKind.Changes, parameter);
            return true;
        }
        if (type == typeof(Human<TOut>))
        {
            plan = Special(ParameterKind.Human, parameter);
            return true;
        }
        if (type == typeof(NodeContext) || type == typeof(NodeContext<TOut>))
        {
            plan = Special(ParameterKind.Context, parameter);
            return true;
        }
        if (type == typeof(IReadOnlyContext))
        {
            plan = Special(ParameterKind.ReadOnlyContext, parameter);
            return true;
        }
        if (type == typeof(RuntimeResources))
        {
            plan = Special(ParameterKind.Resources, parameter);
            return true;
        }
        if (type == typeof(ArtifactEvent))
        {
            plan = Special(ParameterKind.Trigger, parameter);
            return true;
        }
        if (type == typeof(IProgress<string>))
        {
            plan = Special(ParameterKind.StringProgress, parameter);
            return true;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(NodeContext<>))
        {
            throw new InvalidOperationException(
                $"node method parameter '{parameter.Name}' uses {type.Name}, but the node output is {typeof(TOut).Name}");
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Human<>))
        {
            throw new InvalidOperationException(
                $"node method parameter '{parameter.Name}' uses {type.Name}, but the node output is {typeof(TOut).Name}");
        }
        plan = default!;
        return false;
    }

    private static ParameterPlan ImplicitPlan(
        ParameterInfo parameter,
        object? defaultValue,
        bool hasDefault,
        bool allowsNull,
        bool forceImplicit)
    {
        var type = parameter.ParameterType;
        var unscoped = parameter.GetCustomAttribute<UnscopedAttribute>() is not null;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Artifact<>))
        {
            return new ParameterPlan(ParameterKind.Artifact, parameter, null,
                type.GetGenericArguments()[0], defaultValue, hasDefault, allowsNull,
                Implicit: true, Unscoped: unscoped, ForceImplicit: forceImplicit);
        }
        if (type == typeof(IArtifact))
        {
            return new ParameterPlan(ParameterKind.AnyArtifact, parameter, null,
                null, defaultValue, hasDefault, allowsNull,
                Implicit: true, Unscoped: unscoped, ForceImplicit: forceImplicit);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var element = type.GetGenericArguments()[0];
            if (element.IsGenericType && element.GetGenericTypeDefinition() == typeof(Artifact<>))
            {
                return new ParameterPlan(ParameterKind.ManyArtifacts, parameter, null,
                    element, defaultValue, hasDefault, allowsNull,
                    Implicit: true, Unscoped: unscoped, ForceImplicit: forceImplicit);
            }
            return new ParameterPlan(ParameterKind.ManyPayloads, parameter, null,
                element, defaultValue, hasDefault, allowsNull,
                Implicit: true, Unscoped: unscoped, ForceImplicit: forceImplicit);
        }
        var payloadType = Nullable.GetUnderlyingType(type) ?? type;
        return new ParameterPlan(ParameterKind.Payload, parameter, null,
            payloadType, defaultValue, hasDefault, allowsNull,
            Implicit: true, Unscoped: unscoped, ForceImplicit: forceImplicit);
    }

    private static ParameterPlan InputPlan(
        ParameterInfo parameter,
        string inputKey,
        object? defaultValue,
        bool hasDefault,
        bool allowsNull)
    {
        var type = parameter.ParameterType;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Artifact<>))
        {
            return new ParameterPlan(ParameterKind.Artifact, parameter, inputKey,
                type.GetGenericArguments()[0], defaultValue, hasDefault, allowsNull);
        }
        if (type == typeof(IArtifact))
        {
            return new ParameterPlan(ParameterKind.AnyArtifact, parameter, inputKey,
                null, defaultValue, hasDefault, allowsNull);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var element = type.GetGenericArguments()[0];
            if (element.IsGenericType && element.GetGenericTypeDefinition() == typeof(Artifact<>))
            {
                return new ParameterPlan(ParameterKind.ManyArtifacts, parameter, inputKey,
                    element, defaultValue, hasDefault, allowsNull);
            }
            return new ParameterPlan(ParameterKind.ManyPayloads, parameter, inputKey,
                element, defaultValue, hasDefault, allowsNull);
        }
        return new ParameterPlan(ParameterKind.Payload, parameter, inputKey,
            type, defaultValue, hasDefault, allowsNull);
    }

    private static ParameterPlan Special(ParameterKind kind, ParameterInfo parameter) =>
        new(kind, parameter, null, null, null, false, true);

    private static bool IsArtifactInputType(Type type) =>
        type == typeof(IArtifact) ||
        (type.IsGenericType &&
         (type.GetGenericTypeDefinition() == typeof(Artifact<>) ||
          (type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) &&
           type.GetGenericArguments()[0].IsGenericType &&
           type.GetGenericArguments()[0].GetGenericTypeDefinition() == typeof(Artifact<>))));

    private static bool AllowsNull(ParameterInfo parameter, NullabilityInfoContext nullability)
    {
        var type = parameter.ParameterType;
        if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
        {
            var info = nullability.Create(parameter);
            return type.IsValueType ||
                   info.WriteState == NullabilityState.Nullable ||
                   info.ReadState == NullabilityState.Nullable;
        }
        return false;
    }

    private static ReturnInfo<TOut> BuildReturnInfo<TOut>(string nodeName, MethodInfo method)
    {
        var returnType = method.ReturnType;
        if (returnType == typeof(void) || returnType == typeof(Task) || returnType == typeof(ValueTask))
        {
            return new ReturnInfo<TOut>(ReturnKind.Void, ValueKind.None);
        }
        var wrapper = ReturnKind.Sync;
        var inner = returnType;
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            wrapper = ReturnKind.Task;
            inner = returnType.GetGenericArguments()[0];
        }
        else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            wrapper = ReturnKind.ValueTask;
            inner = returnType.GetGenericArguments()[0];
        }
        if (inner == typeof(NodeOutput<TOut>))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.NodeOutput);
        }
        if (inner.IsGenericType && inner.GetGenericTypeDefinition() == typeof(Linked<>) &&
            inner.GetGenericArguments()[0] == typeof(TOut))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.Linked);
        }
        if (inner.IsGenericType && inner.GetGenericTypeDefinition() == typeof(ArtifactDraft<>) &&
            inner.GetGenericArguments()[0] == typeof(TOut))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.ArtifactDraft);
        }
        if (inner.IsGenericType && inner.GetGenericTypeDefinition() == typeof(Updated<>) &&
            inner.GetGenericArguments()[0] == typeof(TOut))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.Updated);
        }
        if (inner == typeof(NodeOutput))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.NodeOutputBase);
        }
        if (typeof(TOut).IsAssignableFrom(inner) ||
            Nullable.GetUnderlyingType(inner) == typeof(TOut))
        {
            return new ReturnInfo<TOut>(wrapper, ValueKind.Payload);
        }
        throw new InvalidOperationException(
            $"node '{nodeName}': method '{method.Name}' returns unsupported return type " +
            $"'{returnType.Name}'; expected {typeof(TOut).Name}, NodeOutput<{typeof(TOut).Name}> or an async variant");
    }

    private enum ParameterKind
    {
        Artifact,
        AnyArtifact,
        Payload,
        ManyArtifacts,
        ManyPayloads,
        Service,
        CancellationToken,
        Progress,
        Outbox,
        Access,
        Changes,
        Human,
        Context,
        ReadOnlyContext,
        Resources,
        Trigger,
        StringProgress,
    }

    private sealed record ParameterPlan(
        ParameterKind Kind,
        ParameterInfo Parameter,
        string? InputKey,
        Type? ArtifactElementType,
        object? DefaultValue,
        bool HasDefault,
        bool AllowsNull,
        bool Implicit = false,
        bool Unscoped = false,
        bool ForceImplicit = false);

    private sealed record ReturnInfo<TOut>(ReturnKind Kind, ValueKind InnerKind);

    private enum ReturnKind
    {
        Sync,
        Task,
        ValueTask,
        Void,
    }

    private enum ValueKind
    {
        None,
        Payload,
        NodeOutput,
        NodeOutputBase,
        Linked,
        ArtifactDraft,
        Updated,
    }

    private sealed class BoundNodeMethod<TOut>(
        string nodeName,
        Delegate compute,
        ParameterInfo[] parameters,
        ParameterPlan[] plans,
        ReturnInfo<TOut> returnInfo)
    {
        public async Task<NodeOutput<TOut>> InvokeAsync(NodeContext<TOut> context)
        {
            var args = new object?[parameters.Length];
            Progress? progress = null;
            Outbox? outbox = null;
            Access? access = null;
            Changes? changes = null;
            Human<TOut>? human = null;
            IProgress<string>? stringProgress = null;
            for (var i = 0; i < plans.Length; i++)
            {
                var plan = plans[i];
                args[i] = plan.Kind switch
                {
                    ParameterKind.CancellationToken => context.CancellationToken,
                    ParameterKind.Progress => progress ??= new Progress(context),
                    ParameterKind.Outbox => outbox ??= new Outbox(context),
                    ParameterKind.Access => access ??= context.Resources.CreateAccess(),
                    ParameterKind.Changes => changes ??= new Changes(context),
                    ParameterKind.Human => human ??= new Human<TOut>(context),
                    ParameterKind.Context => context,
                    ParameterKind.ReadOnlyContext => context.Context,
                    ParameterKind.Resources => context.Resources,
                    ParameterKind.Trigger => context.Trigger,
                    ParameterKind.StringProgress => stringProgress ??= context.AsProgress(),
                    ParameterKind.Service => ResolveService(plan, context),
                    _ when plan.Implicit => ResolveImplicitOrService(plan, context),
                    _ => ResolveInput(plan, context),
                };
            }
            object? raw;
            try
            {
                raw = compute.Method.Invoke(compute.Target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
            return await ConvertResultAsync(raw, context.CancellationToken).ConfigureAwait(false);
        }

        private async Task<NodeOutput<TOut>> ConvertResultAsync(object? raw, CancellationToken cancellationToken)
        {
            if (returnInfo.Kind == ReturnKind.Void)
            {
                if (raw is Task task)
                {
                    await task.ConfigureAwait(false);
                }
                else if (raw is ValueTask valueTask)
                {
                    await valueTask.ConfigureAwait(false);
                }
                return NodeOutput<TOut>.None;
            }
            if (returnInfo.Kind == ReturnKind.Task)
            {
                var task = (Task)(raw ?? throw new InvalidOperationException(
                    $"node '{nodeName}': method returned null instead of a Task"));
                await task.ConfigureAwait(false);
                if (returnInfo.InnerKind == ValueKind.None)
                {
                    return NodeOutput<TOut>.None;
                }
                var result = task.GetType().GetProperty("Result")!.GetValue(task);
                return ConvertValue(result);
            }
            if (returnInfo.Kind == ReturnKind.ValueTask)
            {
                var rawType = raw?.GetType() ?? throw new InvalidOperationException(
                    $"node '{nodeName}': method returned null instead of a ValueTask");
                var asTask = rawType.GetMethod("AsTask", BindingFlags.Public | BindingFlags.Instance)
                             ?? throw new InvalidOperationException(
                                 $"node '{nodeName}': ValueTask has no AsTask()");
                var task = (Task)asTask.Invoke(raw, null)!;
                await task.ConfigureAwait(false);
                var result = task.GetType().GetProperty("Result")!.GetValue(task);
                return ConvertValue(result);
            }
            return ConvertValue(raw);
        }

        private NodeOutput<TOut> ConvertValue(object? value)
        {
            switch (returnInfo.InnerKind)
            {
                case ValueKind.NodeOutput:
                    if (value is NodeOutput<TOut> typed)
                    {
                        return typed;
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} instead of NodeOutput<{typeof(TOut).Name}>");
                case ValueKind.NodeOutputBase:
                    if (value is NodeOutput<TOut> typedOutput)
                    {
                        return typedOutput;
                    }
                    if (value is NodeOutput output && output.Kind == NodeOutputKind.None)
                    {
                        return NodeOutput<TOut>.None;
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} that is not NodeOutput<{typeof(TOut).Name}>");
                case ValueKind.Linked:
                    if (value is null)
                    {
                        return NodeOutput<TOut>.None;
                    }
                    if (value is Linked<TOut> linked)
                    {
                        return NodeOutput.Create(linked.Data, linked.Id, linked.Links.ToArray());
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} instead of Linked<{typeof(TOut).Name}>");
                case ValueKind.ArtifactDraft:
                    if (value is null)
                    {
                        return NodeOutput<TOut>.None;
                    }
                    if (value is ArtifactDraft<TOut> draft)
                    {
                        return NodeOutput.Create(draft.Data, draft.Id);
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} instead of ArtifactDraft<{typeof(TOut).Name}>");
                case ValueKind.Updated:
                    if (value is null)
                    {
                        return NodeOutput<TOut>.None;
                    }
                    if (value is Updated<TOut> updated)
                    {
                        return NodeOutput.Updated(updated.Id, updated.Data, updated.ExpectedVersion);
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} instead of Updated<{typeof(TOut).Name}>");
                case ValueKind.Payload:
                    if (value is null)
                    {
                        return NodeOutput<TOut>.None;
                    }
                    if (value is TOut payload)
                    {
                        if (payload is null)
                        {
                            return NodeOutput<TOut>.None;
                        }
                        return NodeOutput.Create(payload);
                    }
                    throw new InvalidOperationException(
                        $"node '{nodeName}': method returned {Describe(value)} instead of {typeof(TOut).Name}");
                default:
                    return NodeOutput<TOut>.None;
            }
        }

        private static string Describe(object? value) =>
            value is null ? "null" : value.GetType().Name;

        private object? ResolveImplicitOrService(ParameterPlan plan, NodeContext<TOut> context)
        {
            var parameterType = plan.Parameter.ParameterType;
            if (!plan.ForceImplicit)
            {
                var service = context.Resources.GetService(parameterType);
                if (service is not null)
                {
                    return service;
                }
            }
            switch (plan.Kind)
            {
                case ParameterKind.Artifact:
                    {
                        var artifact = context.ResolveImplicitArtifact(plan.ArtifactElementType!, plan.Unscoped);
                        if (artifact is null)
                        {
                            return MissingImplicit(plan, plan.ArtifactElementType!);
                        }
                        if (parameterType.IsInstanceOfType(artifact))
                        {
                            return artifact;
                        }
                        throw new InvalidOperationException(
                            $"node '{nodeName}': implicit input for parameter '{plan.Parameter.Name}' is " +
                            $"{artifact.DataType.Name}, not {plan.ArtifactElementType!.Name}");
                    }
                case ParameterKind.AnyArtifact:
                    {
                        var artifact = context.TryResolveImplicitAny(plan.Unscoped);
                        return artifact ?? MissingImplicit(plan, typeof(IArtifact));
                    }
                case ParameterKind.Payload:
                    {
                        var artifact = context.ResolveImplicitArtifact(plan.ArtifactElementType!, plan.Unscoped);
                        if (artifact is null)
                        {
                            return MissingImplicit(plan, plan.ArtifactElementType!);
                        }
                        var expected = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
                        if (artifact.Data is not null && expected.IsInstanceOfType(artifact.Data))
                        {
                            return artifact.Data;
                        }
                        throw new InvalidOperationException(
                            $"node '{nodeName}': implicit input for parameter '{plan.Parameter.Name}' resolves to " +
                            $"{artifact.DataType.Name}, not {expected.Name}");
                    }
                case ParameterKind.ManyArtifacts:
                    {
                        var payloadType = plan.ArtifactElementType!.IsGenericType
                            ? plan.ArtifactElementType.GetGenericArguments()[0]
                            : plan.ArtifactElementType;
                        var items = context.ResolveImplicitArtifacts(payloadType, plan.Unscoped);
                        var array = Array.CreateInstance(plan.ArtifactElementType!, items.Count);
                        for (var i = 0; i < items.Count; i++)
                        {
                            if (!plan.ArtifactElementType!.IsInstanceOfType(items[i]))
                            {
                                throw new InvalidOperationException(
                                    $"node '{nodeName}': implicit input item {i} is {items[i].DataType.Name}, " +
                                    $"not {payloadType.Name}");
                            }
                            array.SetValue(items[i], i);
                        }
                        return array;
                    }
                case ParameterKind.ManyPayloads:
                    {
                        var items = context.ResolveImplicitArtifacts(plan.ArtifactElementType!, plan.Unscoped);
                        var array = Array.CreateInstance(plan.ArtifactElementType!, items.Count);
                        for (var i = 0; i < items.Count; i++)
                        {
                            if (items[i].Data is null || !plan.ArtifactElementType!.IsInstanceOfType(items[i].Data))
                            {
                                throw new InvalidOperationException(
                                    $"node '{nodeName}': implicit input item {i} is {items[i].DataType.Name}, " +
                                    $"not {plan.ArtifactElementType!.Name}");
                            }
                            array.SetValue(items[i].Data, i);
                        }
                        return array;
                    }
                default:
                    throw new InvalidOperationException($"unsupported implicit input kind {plan.Kind}");
            }
        }

        private object? MissingImplicit(ParameterPlan plan, Type expected)
        {
            if (plan.HasDefault)
            {
                return plan.DefaultValue;
            }
            if (plan.AllowsNull)
            {
                return null;
            }
            throw new MissingInputException(nodeName, plan.Parameter.Name ?? expected.Name, expected);
        }

        private object? ResolveService(ParameterPlan plan, NodeContext context)
        {
            var type = plan.Parameter.ParameterType;
            var service = context.Resources.GetService(type);
            if (service is not null)
            {
                return service;
            }
            if (plan.HasDefault)
            {
                return plan.DefaultValue;
            }
            if (plan.AllowsNull)
            {
                return null;
            }
            throw new MissingResourceException(type);
        }

        private object? ResolveInput(ParameterPlan plan, NodeContext<TOut> context)
        {
            var key = plan.InputKey!;
            switch (plan.Kind)
            {
                case ParameterKind.Artifact:
                    {
                        var artifact = context.GetAny(key);
                        if (artifact is null)
                        {
                            return MissingSingle(plan, key);
                        }
                        if (plan.Parameter.ParameterType.IsInstanceOfType(artifact))
                        {
                            return artifact;
                        }
                        throw new InvalidOperationException(
                            $"input '{key}' is {artifact.DataType.Name}, not " +
                            $"{plan.ArtifactElementType!.Name}");
                    }
                case ParameterKind.AnyArtifact:
                    {
                        var artifact = context.GetAny(key);
                        return artifact ?? MissingSingle(plan, key);
                    }
                case ParameterKind.Payload:
                    {
                        var artifact = context.GetAny(key);
                        if (artifact is null)
                        {
                            return MissingSingle(plan, key);
                        }
                        if (artifact.Data is not null &&
                            plan.Parameter.ParameterType.IsInstanceOfType(artifact.Data))
                        {
                            return artifact.Data;
                        }
                        throw new InvalidOperationException(
                            $"input '{key}' resolves to {artifact.DataType.Name}, not " +
                            $"{plan.Parameter.ParameterType.Name}");
                    }
                case ParameterKind.ManyArtifacts:
                    {
                        var all = context.GetAllAny(key);
                        var elementType = plan.ArtifactElementType!;
                        var array = Array.CreateInstance(elementType, all.Count);
                        for (var i = 0; i < all.Count; i++)
                        {
                            if (!elementType.IsInstanceOfType(all[i]))
                            {
                                throw new InvalidOperationException(
                                    $"input '{key}' item {i} is {all[i].DataType.Name}, not " +
                                    $"{elementType.GetGenericArguments()[0].Name}");
                            }
                            array.SetValue(all[i], i);
                        }
                        return array;
                    }
                case ParameterKind.ManyPayloads:
                    {
                        var all = context.GetAllAny(key);
                        var elementType = plan.ArtifactElementType!;
                        var array = Array.CreateInstance(elementType, all.Count);
                        for (var i = 0; i < all.Count; i++)
                        {
                            if (all[i].Data is null || !elementType.IsInstanceOfType(all[i].Data))
                            {
                                throw new InvalidOperationException(
                                    $"input '{key}' item {i} is {all[i].DataType.Name}, not {elementType.Name}");
                            }
                            array.SetValue(all[i].Data, i);
                        }
                        return array;
                    }
                default:
                    throw new InvalidOperationException($"unsupported input kind {plan.Kind}");
            }
        }

        private object? MissingSingle(ParameterPlan plan, string key)
        {
            if (plan.HasDefault)
            {
                return plan.DefaultValue;
            }
            if (plan.AllowsNull)
            {
                return null;
            }
            throw new InvalidOperationException(
                $"node '{nodeName}': parameter '{plan.Parameter.Name}' requires input '{key}', but no artifact was resolved");
        }
    }
}
