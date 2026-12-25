using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Reactifact.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class NodeMethodGenerator : IIncrementalGenerator
{
    private const string NodeAttribute = "Reactifact.NodeAttribute";

    private static readonly DiagnosticDescriptor ReflectionFallback = new(
        id: "REACTIFACT001",
        title: "[Node] method falls back to reflection binding",
        messageFormat: "Method '{0}' is not lowered by the Reactifact source generator and will use the reflection NodeMethodBinder; this fallback is not trimming/AOT friendly",
        category: "Reactifact",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly SymbolDisplayFormat DisplayFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NodeAttribute,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => Extract(ctx))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!)
            .Collect();

        context.RegisterSourceOutput(models, static (spc, items) => Emit(spc, items));

        var unsupported = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NodeAttribute,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => Unsupported(ctx))
            .Where(static item => item is not null)
            .Select(static (item, _) => item!)
            .Collect();
        context.RegisterSourceOutput(unsupported, static (spc, items) =>
        {
            foreach (var item in items)
            {
                spc.ReportDiagnostic(Diagnostic.Create(ReflectionFallback, item.Location, item.MethodName));
            }
        });
    }

    private static UnsupportedNode? Unsupported(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not IMethodSymbol method)
        {
            return null;
        }
        var model = Extract(context);
        if (model is not null)
        {
            return null;
        }
        var location = method.Locations.FirstOrDefault() ?? Location.None;
        return new UnsupportedNode(method.Name, location);
    }

    private static NodeMethodModel? Extract(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not IMethodSymbol method || method.MethodKind != MethodKind.Ordinary)
        {
            return null;
        }
        if (method.IsGenericMethod || method.ContainingType.IsGenericType)
        {
            return null;
        }
        if (method.DeclaredAccessibility == Accessibility.Private && method.ContainingType.DeclaredAccessibility == Accessibility.Private)
        {
            return null;
        }
        if (!IsAccessible(method.ContainingType))
        {
            return null;
        }
        foreach (var parameter in method.Parameters)
        {
            if (parameter.RefKind != RefKind.None || !IsAccessible(parameter.Type))
            {
                return null;
            }
            if (parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is not null)
            {
                return null;
            }
        }
        if (!IsAccessible(method.ReturnType))
        {
            return null;
        }
        var returnInfo = ParseReturn(method.ReturnType);
        if (returnInfo is null)
        {
            return null;
        }
        var parameters = new List<ParameterModel>(method.Parameters.Length);
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];
            var plan = ParseParameter(parameter, returnInfo.OutputType);
            if (plan is null)
            {
                return null;
            }
            parameters.Add(plan);
        }
        return new NodeMethodModel(
            method.ContainingType.ToDisplayString(DisplayFormat),
            method.Name,
            method.IsStatic,
            method.ReturnType.ToDisplayString(DisplayFormat),
            returnInfo.Wrapper,
            returnInfo.Kind,
            returnInfo.OutputType.ToDisplayString(DisplayFormat),
            returnInfo.Conversion,
            parameters);
    }

    private static ReturnModel? ParseReturn(ITypeSymbol returnType)
    {
        if (IsNamed(returnType, "System.Threading.Tasks", "Task", 1))
        {
            var inner = ((INamedTypeSymbol)returnType).TypeArguments[0];
            return ParseInner(inner, ReturnWrapper.Task);
        }
        if (IsNamed(returnType, "System.Threading.Tasks", "ValueTask", 1))
        {
            var inner = ((INamedTypeSymbol)returnType).TypeArguments[0];
            return ParseInner(inner, ReturnWrapper.ValueTask);
        }
        if (IsNamed(returnType, "Reactifact", "NodeOutput", 0) ||
            returnType.SpecialType == SpecialType.System_Void ||
            IsNamed(returnType, "System.Threading.Tasks", "Task", 0) ||
            IsNamed(returnType, "System.Threading.Tasks", "ValueTask", 0))
        {
            return null;
        }
        return ParseInner(returnType, ReturnWrapper.Sync);
    }

    private static ReturnModel? ParseInner(ITypeSymbol inner, ReturnWrapper wrapper)
    {
        if (IsNamed(inner, "Reactifact", "NodeOutput", 1))
        {
            var output = ((INamedTypeSymbol)inner).TypeArguments[0];
            if (!IsAccessible(output))
            {
                return null;
            }
            return new ReturnModel(wrapper, ReturnKind.NodeOutput, output, ConversionKind.NodeOutput);
        }
        if (IsNamed(inner, "Reactifact", "Linked", 1))
        {
            var output = ((INamedTypeSymbol)inner).TypeArguments[0];
            if (!IsAccessible(output))
            {
                return null;
            }
            return new ReturnModel(wrapper, ReturnKind.Payload, output, ConversionKind.Linked);
        }
        if (IsNamed(inner, "Reactifact", "Updated", 1))
        {
            var output = ((INamedTypeSymbol)inner).TypeArguments[0];
            if (!IsAccessible(output))
            {
                return null;
            }
            return new ReturnModel(wrapper, ReturnKind.Payload, output, ConversionKind.Updated);
        }
        if (IsNamed(inner, "Reactifact", "NodeOutput", 0))
        {
            return null;
        }
        if (IsNamed(inner, "System", "Nullable", 1))
        {
            var underlying = ((INamedTypeSymbol)inner).TypeArguments[0];
            if (!underlying.IsValueType || !IsAccessible(underlying))
            {
                return null;
            }
            return new ReturnModel(wrapper, ReturnKind.Payload, underlying, ConversionKind.NullableValue);
        }
        if (!IsAccessible(inner))
        {
            return null;
        }
        var conversion = inner.IsValueType ? ConversionKind.Value : ConversionKind.Reference;
        return new ReturnModel(wrapper, ReturnKind.Payload, inner, conversion);
    }

    private static ParameterModel? ParseParameter(IParameterSymbol parameter, ITypeSymbol outputType)
    {
        var type = parameter.Type;
        var allowsNull = parameter.Type.NullableAnnotation == NullableAnnotation.Annotated ||
                         (parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is null) ||
                         IsNullableValueType(type);
        var hasNullDefault = parameter.HasExplicitDefaultValue && parameter.ExplicitDefaultValue is null;
        var fromInput = parameter.GetAttributes().Any(a => IsAttribute(a, "Reactifact", "FromInputAttribute"));
        var fromService = parameter.GetAttributes().Any(a => IsAttribute(a, "Reactifact", "FromServiceAttribute"));
        string? forcedInputName = null;
        if (fromInput)
        {
            var attr = parameter.GetAttributes().First(a => IsAttribute(a, "Reactifact", "FromInputAttribute"));
            if (attr.ConstructorArguments.Length == 0 || attr.ConstructorArguments[0].Value is not string attrName || string.IsNullOrWhiteSpace(attrName))
            {
                return null;
            }
            forcedInputName = attrName;
        }
        if (fromInput && fromService)
        {
            return null;
        }
        var name = parameter.Name;
        var typeDisplay = type.ToDisplayString(DisplayFormat);
        var suffix = $"_{name}";
        if (!fromInput && !fromService && TrySpecial(type, outputType, out var specialKind))
        {
            return new ParameterModel(name, typeDisplay, specialKind, null, false, false, false, null, null);
        }
        if ((IsNamed(type, "Reactifact", "Human", 1) && !IsNamed(((INamedTypeSymbol)type).TypeArguments[0], "Reactifact", "NodeContext", 0)) ||
            (IsNamed(type, "Reactifact", "Human", 1) && !SymbolEqualityComparer.Default.Equals(((INamedTypeSymbol)type).TypeArguments[0], outputType)) ||
            (IsNamed(type, "Reactifact", "NodeContext", 1) && !SymbolEqualityComparer.Default.Equals(((INamedTypeSymbol)type).TypeArguments[0], outputType)))
        {
            if (IsNamed(type, "Reactifact", "Human", 1) || IsNamed(type, "Reactifact", "NodeContext", 1))
            {
                return null;
            }
        }
        if (!fromService)
        {
            if (IsNamed(type, "Reactifact", "Artifact", 1))
            {
                var artifactType = ((INamedTypeSymbol)type).TypeArguments[0].ToDisplayString(DisplayFormat);
                return new ParameterModel(name, typeDisplay, "Artifact", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, artifactType, artifactType);
            }
            if (IsNamed(type, "System.Collections.Generic", "IReadOnlyList", 1))
            {
                var element = ((INamedTypeSymbol)type).TypeArguments[0];
                if (IsNamed(element, "Reactifact", "Artifact", 1))
                {
                    var artifactType = ((INamedTypeSymbol)element).TypeArguments[0].ToDisplayString(DisplayFormat);
                    return new ParameterModel(name, typeDisplay, "ManyArtifacts", forcedInputName ?? name, fromInput, false, false, artifactType, artifactType);
                }
                var elementDisplay = element.ToDisplayString(DisplayFormat);
                return new ParameterModel(name, typeDisplay, "ManyPayloads", forcedInputName ?? name, fromInput, false, false, elementDisplay, elementDisplay);
            }
            if (IsNamed(type, "Reactifact", "IArtifact", 0))
            {
                return new ParameterModel(name, typeDisplay, "AnyArtifact", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, null, null);
            }
            var dataType = IsNamed(type, "System", "Nullable", 1)
                ? ((INamedTypeSymbol)type).TypeArguments[0]
                : type;
            if (dataType.IsRefLikeType || dataType.TypeKind == TypeKind.Pointer || dataType.TypeKind == TypeKind.FunctionPointer)
            {
                return null;
            }
            var dataDisplay = dataType.ToDisplayString(DisplayFormat);
            return new ParameterModel(name, typeDisplay, "Payload", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, dataDisplay, dataDisplay);
        }
        if (fromService && (type.IsValueType && !IsNullableValueType(type)))
        {
            // Services are reference types/resources; fall back to the reflection binder.
            return null;
        }
        return new ParameterModel(name, typeDisplay, "Service", null, false, true, hasNullDefault || allowsNull || true, null, null);
    }

    private static bool TrySpecial(ITypeSymbol type, ITypeSymbol outputType, out string kind)
    {
        if (IsNamed(type, "System.Threading", "CancellationToken", 0))
        {
            kind = "CancellationToken";
            return true;
        }
        if (IsNamed(type, "Reactifact", "Progress", 0))
        {
            kind = "Progress";
            return true;
        }
        if (IsNamed(type, "Reactifact", "Outbox", 0))
        {
            kind = "Outbox";
            return true;
        }
        if (IsNamed(type, "Reactifact", "Changes", 0))
        {
            kind = "Changes";
            return true;
        }
        if (IsNamed(type, "Reactifact", "Access", 0))
        {
            kind = "Access";
            return true;
        }
        if (IsNamed(type, "Reactifact", "Human", 1) &&
            SymbolEqualityComparer.Default.Equals(((INamedTypeSymbol)type).TypeArguments[0], outputType))
        {
            kind = "Human";
            return true;
        }
        if ((IsNamed(type, "Reactifact", "NodeContext", 0) ||
             (IsNamed(type, "Reactifact", "NodeContext", 1) &&
              SymbolEqualityComparer.Default.Equals(((INamedTypeSymbol)type).TypeArguments[0], outputType))))
        {
            kind = "Context";
            return true;
        }
        if (IsNamed(type, "Reactifact", "IReadOnlyContext", 0))
        {
            kind = "ReadOnlyContext";
            return true;
        }
        if (IsNamed(type, "Reactifact", "RuntimeResources", 0))
        {
            kind = "Resources";
            return true;
        }
        if (IsNamed(type, "Reactifact", "ArtifactEvent", 0))
        {
            kind = "Trigger";
            return true;
        }
        if (IsNamed(type, "System", "IProgress", 1) &&
            ((INamedTypeSymbol)type).TypeArguments[0].SpecialType == SpecialType.System_String)
        {
            kind = "StringProgress";
            return true;
        }
        kind = "";
        return false;
    }

    private static bool IsAccessible(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return IsAccessible(array.ElementType);
        }
        if (type is IPointerTypeSymbol || type is IFunctionPointerTypeSymbol || type.TypeKind == TypeKind.TypeParameter)
        {
            return false;
        }
        if (type.SpecialType != SpecialType.None)
        {
            return true;
        }
        if (type is INamedTypeSymbol named)
        {
            if (named.IsTupleType)
            {
                return named.TupleElements.All(element => IsAccessible(element.Type));
            }
            if (named.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
            if (named.ContainingType is not null && !IsAccessible(named.ContainingType))
            {
                return false;
            }
            foreach (var argument in named.TypeArguments)
            {
                if (!IsAccessible(argument))
                {
                    return false;
                }
            }
            return true;
        }
        return false;
    }

    private static bool IsNullableValueType(ITypeSymbol type) =>
        IsNamed(type, "System", "Nullable", 1);

    private static bool IsNamed(ITypeSymbol type, string ns, string name, int arity = -1)
    {
        if (type is not INamedTypeSymbol named)
        {
            return false;
        }
        var definition = named.OriginalDefinition;
        return definition.Name == name &&
               definition.Arity == (arity < 0 ? definition.Arity : arity) &&
               definition.ContainingNamespace?.ToDisplayString() == ns;
    }

    private static bool IsAttribute(AttributeData attribute, string ns, string name)
    {
        var type = attribute.AttributeClass;
        return type is not null && type.Name == name && type.ContainingNamespace?.ToDisplayString() == ns;
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<NodeMethodModel> models)
    {
        if (models.IsDefaultOrEmpty)
        {
            return;
        }
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable disable");
        builder.AppendLine("namespace Reactifact.Generated");
        builder.AppendLine("{");
        builder.AppendLine("    internal static class NodeMethodBinders");
        builder.AppendLine("    {");
        for (var index = 0; index < models.Length; index++)
        {
            EmitDelegate(builder, models[index], index);
        }
        builder.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        builder.AppendLine("        internal static void Initialize()");
        builder.AppendLine("        {");
        for (var index = 0; index < models.Length; index++)
        {
            EmitRegistration(builder, models[index], index);
        }
        builder.AppendLine("        }");
        builder.AppendLine();
        builder.AppendLine("        private static void Register([global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicMethods)] global::System.Type type, string methodName, global::System.Reflection.BindingFlags flags, global::System.Type[] parameters, global::Reactifact.NodeBinderFactory factory)");
        builder.AppendLine("        {");
        builder.AppendLine("            var method = type.GetMethod(methodName, flags, null, parameters, null);");
        builder.AppendLine("            if (method is not null) global::Reactifact.NodeMethodRegistry.Register(method, factory);");
        builder.AppendLine("        }");
        for (var index = 0; index < models.Length; index++)
        {
            EmitFactory(builder, models[index], index);
        }
        builder.AppendLine("    }");
        builder.AppendLine("}");
        context.AddSource("ReactifactNodeBinders.g.cs", builder.ToString());
    }

    private static void EmitDelegate(StringBuilder builder, NodeMethodModel model, int index)
    {
        builder.AppendLine($"        private delegate {model.ReturnTypeDisplay} NodeDelegate_{index}({string.Join(", ", model.Parameters.Select(p => $"{p.TypeDisplay} {p.ParameterName}"))});");
    }

    private static void EmitRegistration(StringBuilder builder, NodeMethodModel model, int index)
    {
        var flags = model.IsStatic
            ? "global::System.Reflection.BindingFlags.Static"
            : "global::System.Reflection.BindingFlags.Instance";
        var parameterTypes = model.Parameters.Count == 0
            ? "global::System.Type.EmptyTypes"
            : $"new global::System.Type[] {{ {string.Join(", ", model.Parameters.Select(p => $"typeof({p.TypeDisplay})"))} }}";
        builder.AppendLine($"            Register(typeof({model.ContainingTypeDisplay}), \"{model.MethodName}\", {flags} | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic, {parameterTypes}, CreateBinder_{index});");
    }

    private static void EmitFactory(StringBuilder builder, NodeMethodModel model, int index)
    {
        builder.AppendLine();
        builder.AppendLine($"        private static global::System.Delegate CreateBinder_{index}(global::System.Delegate compute, global::System.Collections.Generic.IReadOnlyDictionary<string, global::Reactifact.Port> inputs, string nodeName)");
        builder.AppendLine("        {");
        var inputIndex = 0;
        foreach (var parameter in model.Parameters)
        {
            if (parameter.Kind == "Service" || IsSpecial(parameter.Kind))
            {
                continue;
            }
            parameter.InputVariable ??= $"inputKey_{inputIndex}";
            var mode = parameter.FromInput ? "RequireInputKey" : "ResolveInputKey";
            var suffix = parameter.FromInput ? $", nodeName" : "";
            builder.AppendLine($"            var inputKey_{inputIndex} = global::Reactifact.NodeMethodRegistry.{mode}(inputs, \"{parameter.InputName}\"{suffix});");
            inputIndex++;
        }
        builder.AppendLine($"            var invoke = (NodeDelegate_{index})compute.Method.CreateDelegate(typeof(NodeDelegate_{index}), compute.Target);");
        var lambda = model.ReturnWrapper == ReturnWrapper.Sync ? "ctx =>" : "async ctx =>";
        builder.AppendLine($"            return new global::System.Func<global::Reactifact.NodeContext<{model.OutputTypeDisplay}>, global::System.Threading.Tasks.Task<global::Reactifact.NodeOutput<{model.OutputTypeDisplay}>>>({lambda}");
        builder.AppendLine("            {");
        if (model.Parameters.Any(p => IsSpecial(p.Kind) &&
                                      p.Kind is "Progress" or "Outbox" or "Changes" or "Human" or "StringProgress" or "Access"))
        {
            if (model.Parameters.Any(p => p.Kind == "Progress"))
            {
                builder.AppendLine("                global::Reactifact.Progress progress = null;");
            }
            if (model.Parameters.Any(p => p.Kind == "Outbox"))
            {
                builder.AppendLine("                global::Reactifact.Outbox outbox = null;");
            }
            if (model.Parameters.Any(p => p.Kind == "Changes"))
            {
                builder.AppendLine("                global::Reactifact.Changes changes = null;");
            }
            if (model.Parameters.Any(p => p.Kind == "Access"))
            {
                builder.AppendLine("                global::Reactifact.Access access = null;");
            }
            if (model.Parameters.Any(p => p.Kind == "Human"))
            {
                builder.AppendLine($"                global::Reactifact.Human<{model.OutputTypeDisplay}> human = null;");
            }
            if (model.Parameters.Any(p => p.Kind == "StringProgress"))
            {
                builder.AppendLine("                global::System.IProgress<string> stringProgress = null;");
            }
        }
        for (var i = 0; i < model.Parameters.Count; i++)
        {
            builder.AppendLine($"                {model.Parameters[i].TypeDisplay} arg_{i} = default;");
        }
        for (var i = 0; i < model.Parameters.Count; i++)
        {
            EmitParameterResolution(builder, model, model.Parameters[i], i);
        }
        var call = $"invoke({string.Join(", ", Enumerable.Range(0, model.Parameters.Count).Select(i => $"arg_{i}"))})";
        if (model.ReturnWrapper == ReturnWrapper.Sync)
        {
            if (model.ReturnKind == ReturnKind.NodeOutput)
            {
                builder.AppendLine($"                return global::System.Threading.Tasks.Task.FromResult({call});");
            }
            else
            {
                builder.AppendLine($"                var result = {call};");
                builder.AppendLine($"                return global::System.Threading.Tasks.Task.FromResult({ConvertResult(model, "result")});");
            }
        }
        else
        {
            if (model.ReturnKind == ReturnKind.NodeOutput)
            {
                builder.AppendLine($"                return await {call}.ConfigureAwait(false);");
            }
            else
            {
                builder.AppendLine($"                var result = await {call}.ConfigureAwait(false);");
                builder.AppendLine($"                return {ConvertResult(model, "result")};");
            }
        }
        builder.AppendLine("            });");
        builder.AppendLine("        }");
    }

    private static void EmitParameterResolution(StringBuilder builder, NodeMethodModel model, ParameterModel parameter, int index)
    {
        switch (parameter.Kind)
        {
            case "CancellationToken":
                builder.AppendLine($"                arg_{index} = ctx.CancellationToken;");
                return;
            case "Progress":
                builder.AppendLine($"                arg_{index} = progress ??= new global::Reactifact.Progress(ctx);");
                return;
            case "Outbox":
                builder.AppendLine($"                arg_{index} = outbox ??= new global::Reactifact.Outbox(ctx);");
                return;
            case "Changes":
                builder.AppendLine($"                arg_{index} = changes ??= new global::Reactifact.Changes(ctx);");
                return;
            case "Access":
                builder.AppendLine($"                arg_{index} = access ??= ctx.Resources.CreateAccess();");
                return;
            case "Human":
                builder.AppendLine($"                arg_{index} = human ??= new global::Reactifact.Human<{model.OutputTypeDisplay}>(ctx);");
                return;
            case "Context":
                builder.AppendLine($"                arg_{index} = ctx;");
                return;
            case "ReadOnlyContext":
                builder.AppendLine($"                arg_{index} = ctx.Context;");
                return;
            case "Resources":
                builder.AppendLine($"                arg_{index} = ctx.Resources;");
                return;
            case "Trigger":
                builder.AppendLine($"                arg_{index} = ctx.Trigger;");
                return;
            case "StringProgress":
                builder.AppendLine($"                arg_{index} = stringProgress ??= ctx.AsProgress();");
                return;
            case "Service":
                EmitServiceResolution(builder, parameter, index);
                return;
        }
        var keyVar = parameter.InputVariable!;
        if (parameter.FromInput)
        {
            EmitInputResolution(builder, parameter, index, keyVar);
            return;
        }
        builder.AppendLine($"                if ({keyVar} is not null)");
        builder.AppendLine("                {");
        EmitInputResolution(builder, parameter, index, keyVar, indent: "                    ");
        builder.AppendLine("                }");
        builder.AppendLine("                else");
        builder.AppendLine("                {");
        EmitServiceResolution(builder, parameter, index, indent: "                    ");
        builder.AppendLine("                }");
    }

    private static void EmitInputResolution(
        StringBuilder builder,
        ParameterModel parameter,
        int index,
        string keyVar,
        string indent = "                ")
    {
        var missing = parameter.AllowsNull || parameter.HasNullDefault
            ? $"arg_{index} = default;"
            : $"throw new global::System.InvalidOperationException($\"node '{{nodeName}}': parameter '{parameter.ParameterName}' requires input '{{{keyVar}}}', but no artifact was resolved\");";
        switch (parameter.Kind)
        {
            case "Artifact":
                builder.AppendLine($"{indent}var artifact_{index} = ctx.GetAny({keyVar});");
                builder.AppendLine($"{indent}if (artifact_{index} is null) {{ {missing} }}");
                builder.AppendLine($"{indent}else if (artifact_{index} is global::Reactifact.Artifact<{parameter.ArtifactElementDisplay}> typed_{index}) arg_{index} = typed_{index};");
                builder.AppendLine($"{indent}else throw new global::System.InvalidOperationException($\"node '{{nodeName}}': input '{{{keyVar}}}' type mismatch for parameter '{parameter.ParameterName}'\");");
                break;
            case "AnyArtifact":
                builder.AppendLine($"{indent}var artifact_{index} = ctx.GetAny({keyVar});");
                builder.AppendLine($"{indent}if (artifact_{index} is null) {{ {missing} }}");
                builder.AppendLine($"{indent}else arg_{index} = artifact_{index};");
                break;
            case "Payload":
                builder.AppendLine($"{indent}var artifact_{index} = ctx.GetAny({keyVar});");
                builder.AppendLine($"{indent}if (artifact_{index} is null) {{ {missing} }}");
                builder.AppendLine($"{indent}else if (artifact_{index}.Data is {parameter.ArtifactElementDisplay} value_{index}) arg_{index} = value_{index};");
                builder.AppendLine($"{indent}else throw new global::System.InvalidOperationException($\"node '{{nodeName}}': input '{{{keyVar}}}' type mismatch for parameter '{parameter.ParameterName}'\");");
                break;
            case "ManyArtifacts":
                builder.AppendLine($"{indent}arg_{index} = ctx.GetAll<{parameter.ArtifactElementDisplay}>({keyVar});");
                break;
            case "ManyPayloads":
                builder.AppendLine($"{indent}arg_{index} = ctx.GetAll<{parameter.ArtifactElementDisplay}>({keyVar}).Select(static item => item.Data).ToArray();");
                break;
        }
    }

    private static void EmitServiceResolution(
        StringBuilder builder,
        ParameterModel parameter,
        int index,
        string indent = "                ")
    {
        builder.AppendLine($"{indent}var service_{index} = ctx.Resources.GetService(typeof({parameter.TypeDisplay}));");
        if (parameter.AllowsNull || parameter.HasNullDefault)
        {
            builder.AppendLine($"{indent}if (service_{index} is {parameter.TypeDisplay} value_{index}) arg_{index} = value_{index}; else arg_{index} = default;");
        }
        else
        {
            builder.AppendLine($"{indent}if (service_{index} is {parameter.TypeDisplay} value_{index}) arg_{index} = value_{index};");
            builder.AppendLine($"{indent}else throw new global::Reactifact.MissingResourceException(typeof({parameter.TypeDisplay}));");
        }
    }

    private static string ConvertResult(NodeMethodModel model, string resultVariable)
    {
        if (model.Conversion == ConversionKind.NodeOutput)
        {
            return resultVariable;
        }
        if (model.Conversion == ConversionKind.Linked)
        {
            return $"{resultVariable} is null ? global::Reactifact.NodeOutput<{model.OutputTypeDisplay}>.None : global::Reactifact.NodeOutput.Create<{model.OutputTypeDisplay}>({resultVariable}.Data, {resultVariable}.Id, global::System.Linq.Enumerable.ToArray({resultVariable}.Links))";
        }
        if (model.Conversion == ConversionKind.Updated)
        {
            return $"{resultVariable} is null ? global::Reactifact.NodeOutput<{model.OutputTypeDisplay}>.None : global::Reactifact.NodeOutput.Updated<{model.OutputTypeDisplay}>({resultVariable}.Id, {resultVariable}.Data, {resultVariable}.ExpectedVersion)";
        }
        if (model.Conversion == ConversionKind.NullableValue)
        {
            return $"{resultVariable}.HasValue ? global::Reactifact.NodeOutput.Create<{model.OutputTypeDisplay}>({resultVariable}.Value) : global::Reactifact.NodeOutput<{model.OutputTypeDisplay}>.None";
        }
        if (model.Conversion == ConversionKind.Reference)
        {
            return $"{resultVariable} is null ? global::Reactifact.NodeOutput<{model.OutputTypeDisplay}>.None : global::Reactifact.NodeOutput.Create<{model.OutputTypeDisplay}>({resultVariable})";
        }
        return $"global::Reactifact.NodeOutput.Create<{model.OutputTypeDisplay}>({resultVariable})";
    }

    private static bool IsSpecial(string kind) =>
        kind is "CancellationToken" or "Progress" or "Outbox" or "Changes" or "Access" or "Human" or "Context" or
            "ReadOnlyContext" or "Resources" or "Trigger" or "StringProgress";

    private enum ReturnWrapper
    {
        Sync,
        Task,
        ValueTask,
    }

    private enum ReturnKind
    {
        NodeOutput,
        Payload,
    }

    private enum ConversionKind
    {
        NodeOutput,
        Linked,
        Updated,
        Reference,
        Value,
        NullableValue,
    }

    private sealed record ReturnModel(ReturnWrapper Wrapper, ReturnKind Kind, ITypeSymbol OutputType, ConversionKind Conversion);

    private sealed class ParameterModel(
        string parameterName,
        string typeDisplay,
        string kind,
        string? inputName,
        bool fromInput,
        bool fromService,
        bool allowsNull,
        string? artifactElementDisplay,
        string? dataDisplay)
    {
        public string ParameterName { get; } = parameterName;
        public string TypeDisplay { get; } = typeDisplay;
        public string Kind { get; } = kind;
        public string? InputName { get; } = inputName;
        public bool FromInput { get; } = fromInput;
        public bool FromService { get; } = fromService;
        public bool AllowsNull { get; } = allowsNull;
        public bool HasNullDefault { get; } = allowsNull;
        public string? ArtifactElementDisplay { get; } = artifactElementDisplay ?? dataDisplay;
        public string? InputVariable { get; set; }
    }

    private sealed record UnsupportedNode(string MethodName, Location Location);

    private sealed record NodeMethodModel(
        string ContainingTypeDisplay,
        string MethodName,
        bool IsStatic,
        string ReturnTypeDisplay,
        ReturnWrapper ReturnWrapper,
        ReturnKind ReturnKind,
        string OutputTypeDisplay,
        ConversionKind Conversion,
        IReadOnlyList<ParameterModel> Parameters);
}
