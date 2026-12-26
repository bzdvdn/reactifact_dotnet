using Microsoft.CodeAnalysis;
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
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var analyzed = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                NodeAttribute,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => NodeMethodAnalyzer.Analyze(ctx))
            .Where(static item => item is not null)
            .Select(static (item, _) => item!);

        var models = analyzed
            .Where(static item => item.Model is not null)
            .Select(static (item, _) => item.Model!)
            .Collect();
        context.RegisterSourceOutput(models, static (spc, items) => NodeBinderEmitter.Emit(spc, items));

        var unsupported = analyzed
            .Where(static item => item.Unsupported is not null)
            .Select(static (item, _) => item.Unsupported!)
            .Collect();
        context.RegisterSourceOutput(unsupported, static (spc, items) =>
        {
            foreach (var item in items)
            {
                spc.ReportDiagnostic(Diagnostic.Create(ReflectionFallback, item.Location, item.MethodName));
            }
        });
    }
}
