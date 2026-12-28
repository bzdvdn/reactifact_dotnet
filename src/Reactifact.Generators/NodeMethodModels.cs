using Microsoft.CodeAnalysis;

namespace Reactifact.Generators;

internal enum ReturnWrapper
{
    Sync,
    Task,
    ValueTask,
}

internal enum ReturnKind
{
    NodeOutput,
    Payload,
}

internal enum ConversionKind
{
    NodeOutput,
    Linked,
    ArtifactDraft,
    Updated,
    Reference,
    Value,
    NullableValue,
}

internal sealed record ReturnModel(ReturnWrapper Wrapper, ReturnKind Kind, ITypeSymbol OutputType, ConversionKind Conversion);

internal sealed class ParameterModel(
    string parameterName,
    string typeDisplay,
    string kind,
    string? inputName,
    bool fromInput,
    bool fromService,
    bool allowsNull,
    string? artifactElementDisplay,
    string? dataDisplay,
    bool unscoped = false,
    bool forceImplicit = false)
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
    public bool Unscoped { get; } = unscoped;
    public bool ForceImplicit { get; } = forceImplicit;
    public string? InputVariable { get; set; }
}

internal sealed record UnsupportedNode(string MethodName, Location Location);

internal sealed record NodeMethodModel(
    string ContainingTypeDisplay,
    string MethodName,
    bool IsStatic,
    string ReturnTypeDisplay,
    ReturnWrapper ReturnWrapper,
    ReturnKind ReturnKind,
    string OutputTypeDisplay,
    ConversionKind Conversion,
    IReadOnlyList<ParameterModel> Parameters);

internal sealed record NodeAnalysis(NodeMethodModel? Model, UnsupportedNode? Unsupported);
