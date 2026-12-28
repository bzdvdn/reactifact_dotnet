using Microsoft.CodeAnalysis;

namespace Reactifact.Generators;

internal static class NodeMethodAnalyzer
{
    private static readonly SymbolDisplayFormat DisplayFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    public static NodeAnalysis? Analyze(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not IMethodSymbol method)
        {
            return null;
        }
        var model = Extract(context);
        if (model is not null)
        {
            return new NodeAnalysis(model, null);
        }
        var location = method.Locations.FirstOrDefault() ?? Location.None;
        return new NodeAnalysis(null, new UnsupportedNode(method.Name, location));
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
        if (IsNamed(inner, "Reactifact", "ArtifactDraft", 1))
        {
            var output = ((INamedTypeSymbol)inner).TypeArguments[0];
            if (!IsAccessible(output))
            {
                return null;
            }
            return new ReturnModel(wrapper, ReturnKind.Payload, output, ConversionKind.ArtifactDraft);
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
        var unscoped = parameter.GetAttributes().Any(a => IsAttribute(a, "Reactifact", "UnscopedAttribute"));
        var fromContext = unscoped || parameter.GetAttributes().Any(a => IsAttribute(a, "Reactifact", "FromContextAttribute"));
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
        if ((fromInput && fromService) || (fromService && fromContext))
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
                return new ParameterModel(name, typeDisplay, "Artifact", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, artifactType, artifactType, unscoped, fromContext);
            }
            if (IsNamed(type, "System.Collections.Generic", "IReadOnlyList", 1))
            {
                var element = ((INamedTypeSymbol)type).TypeArguments[0];
                if (IsNamed(element, "Reactifact", "Artifact", 1))
                {
                    var artifactType = ((INamedTypeSymbol)element).TypeArguments[0].ToDisplayString(DisplayFormat);
                    return new ParameterModel(name, typeDisplay, "ManyArtifacts", forcedInputName ?? name, fromInput, false, false, artifactType, artifactType, unscoped, fromContext);
                }
                var elementDisplay = element.ToDisplayString(DisplayFormat);
                return new ParameterModel(name, typeDisplay, "ManyPayloads", forcedInputName ?? name, fromInput, false, false, elementDisplay, elementDisplay, unscoped, fromContext);
            }
            if (IsNamed(type, "Reactifact", "IArtifact", 0))
            {
                return new ParameterModel(name, typeDisplay, "AnyArtifact", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, null, null, unscoped, fromContext);
            }
            var dataType = IsNamed(type, "System", "Nullable", 1)
                ? ((INamedTypeSymbol)type).TypeArguments[0]
                : type;
            if (dataType.IsRefLikeType || dataType.TypeKind == TypeKind.Pointer || dataType.TypeKind == TypeKind.FunctionPointer)
            {
                return null;
            }
            var dataDisplay = dataType.ToDisplayString(DisplayFormat);
            return new ParameterModel(name, typeDisplay, "Payload", forcedInputName ?? name, fromInput, false, hasNullDefault || allowsNull, dataDisplay, dataDisplay, unscoped, fromContext);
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

}
