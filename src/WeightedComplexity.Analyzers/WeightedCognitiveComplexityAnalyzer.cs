using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WeightedComplexity.Analyzers;

/// <summary>
/// CCX001: cognitive complexity of a method, plus a weighted share of the complexity of the
/// methods of the same type it calls. Splitting a method into private helpers no longer
/// hides its complexity.
///
/// Effective(m, d) = Own(m) + Σ callees c: Weight(d+1) · Share(c) · Effective(c, d+1)
///   Weight(d) = 1 − first_level_discount · discount_decay^(d−1)   (default 0.5, 0.75, 0.875 …)
///   Share(c)  = 1 / (number of methods in the type that call c)    (when divide_by_caller_count)
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WeightedCognitiveComplexityAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "CCX001";
    public const string Category = "WeightedComplexity";

    internal static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Weighted cognitive complexity is too high",
        messageFormat: "'{0}' has a weighted cognitive complexity of {1} (threshold {2}): {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Cognitive complexity (as in SonarQube S3776) where private methods of the same type that are "
            + "called from a method still count towards it, with a weight that grows the deeper the logic is "
            + "split up. Moving code into private helpers does not make a method less complex."
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolStartAction(OnTypeStart, SymbolKind.NamedType);
    }

    private static void OnTypeStart(SymbolStartAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var methods = new ConcurrentDictionary<IMethodSymbol, MethodData>(
            SymbolEqualityComparer.Default
        );

        context.RegisterSyntaxNodeAction(
            c => CollectMethod(c, type, methods),
            SyntaxKind.MethodDeclaration,
            SyntaxKind.ConstructorDeclaration,
            SyntaxKind.DestructorDeclaration,
            SyntaxKind.OperatorDeclaration,
            SyntaxKind.ConversionOperatorDeclaration,
            SyntaxKind.GetAccessorDeclaration,
            SyntaxKind.SetAccessorDeclaration,
            SyntaxKind.InitAccessorDeclaration,
            SyntaxKind.AddAccessorDeclaration,
            SyntaxKind.RemoveAccessorDeclaration,
            SyntaxKind.PropertyDeclaration,
            SyntaxKind.IndexerDeclaration
        );

        context.RegisterSymbolEndAction(c => Report(c, type, methods));
    }

    // ------------------------------------------------------------------ collection

    private static void CollectMethod(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol type,
        ConcurrentDictionary<IMethodSymbol, MethodData> methods
    )
    {
        if (!TryGetBody(context, out var symbol, out var body, out var location))
        {
            return;
        }

        // Syntax actions of a symbol-start context can also see nested types: keep only our own members.
        if (
            !SymbolEqualityComparer.Default.Equals(
                symbol.ContainingType?.OriginalDefinition,
                type.OriginalDefinition
            )
        )
        {
            return;
        }

        var walker = CognitiveComplexityWalker.Run(
            body,
            context.SemanticModel,
            symbol,
            context.CancellationToken
        );

        var callees = walker
            .ReferencedMethods.Where(m =>
                SymbolEqualityComparer.Default.Equals(
                    m.ContainingType?.OriginalDefinition,
                    type.OriginalDefinition
                )
            )
            .Where(m => !m.IsAbstract)
            .ToImmutableArray();

        var key = CognitiveComplexityWalker.Normalize(symbol);
        methods[key] = new MethodData(key, walker.Complexity, callees, location);
    }

    private static bool TryGetBody(
        SyntaxNodeAnalysisContext context,
        out IMethodSymbol symbol,
        out SyntaxNode? body,
        out Location location
    )
    {
        symbol = null!;
        body = null;
        location = Location.None;
        var model = context.SemanticModel;
        var ct = context.CancellationToken;

        switch (context.Node)
        {
            case BaseMethodDeclarationSyntax method:
                if (method.Body is null && method.ExpressionBody is null)
                {
                    return false; // abstract, extern, partial definition, interface member
                }

                symbol = model.GetDeclaredSymbol(method, ct)!;
                body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
                location = method switch
                {
                    MethodDeclarationSyntax m => m.Identifier.GetLocation(),
                    ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
                    DestructorDeclarationSyntax d => d.Identifier.GetLocation(),
                    OperatorDeclarationSyntax o => o.OperatorToken.GetLocation(),
                    ConversionOperatorDeclarationSyntax c => c.Type.GetLocation(),
                    _ => method.GetLocation(),
                };
                break;

            case AccessorDeclarationSyntax accessor:
                if (accessor.Body is null && accessor.ExpressionBody is null)
                {
                    return false; // auto-property
                }

                symbol = model.GetDeclaredSymbol(accessor, ct)!;
                body = (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody;
                location = accessor.Keyword.GetLocation();
                break;

            case BasePropertyDeclarationSyntax property:
                // Only "int X => expr;" style: accessors with bodies are visited on their own.
                var arrow = property switch
                {
                    PropertyDeclarationSyntax p => p.ExpressionBody,
                    IndexerDeclarationSyntax i => i.ExpressionBody,
                    _ => null,
                };
                if (
                    arrow is null
                    || model.GetDeclaredSymbol(property, ct)
                        is not IPropertySymbol { GetMethod: { } getter }
                )
                {
                    return false;
                }

                symbol = getter;
                body = arrow;
                location = property switch
                {
                    PropertyDeclarationSyntax p => p.Identifier.GetLocation(),
                    IndexerDeclarationSyntax i => i.ThisKeyword.GetLocation(),
                    _ => property.GetLocation(),
                };
                break;

            default:
                return false;
        }

        return symbol is not null;
    }

    // ------------------------------------------------------------------ reporting

    private static void Report(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        ConcurrentDictionary<IMethodSymbol, MethodData> methods
    )
    {
        if (methods.IsEmpty)
        {
            return;
        }

        var tree = type.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree;
        var options = tree is null
            ? WeightedComplexityOptions.Default
            : WeightedComplexityOptions.Read(
                context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree)
            );

        // Only edges that stay inside the analyzed type and match the configured scope.
        var graph = new Dictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>>(
            SymbolEqualityComparer.Default
        );
        foreach (var m in methods.Values)
        {
            graph[m.Symbol] = m
                .Callees.Where(c => methods.ContainsKey(c) && InScope(c, options))
                .ToImmutableArray();
        }

        var callerCount = new Dictionary<IMethodSymbol, int>(SymbolEqualityComparer.Default);
        foreach (var callee in graph.Values.SelectMany(c => c))
        {
            callerCount[callee] = callerCount.TryGetValue(callee, out var n) ? n + 1 : 1;
        }

        var calculator = new WeightedComplexityCalculator(methods, graph, callerCount, options);

        foreach (var method in methods.Values)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            var isCalledInternally = callerCount.ContainsKey(method.Symbol);
            var isEntryPoint =
                method.Symbol.DeclaredAccessibility != Accessibility.Private || !isCalledInternally;
            if (options.ReportOn == ReportOn.EntryPoints && !isEntryPoint)
            {
                continue;
            }

            var result = calculator.Evaluate(method.Symbol);
            if (result.Total <= options.Threshold)
            {
                continue;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    Rule,
                    method.Location,
                    DisplayName(method.Symbol),
                    Format(result.Total),
                    options.Threshold,
                    result.Breakdown
                )
            );
        }
    }

    private static bool InScope(IMethodSymbol method, WeightedComplexityOptions options) =>
        options.CalleeScope == CalleeScope.All
        || method.DeclaredAccessibility == Accessibility.Private;

    private static string DisplayName(IMethodSymbol method) =>
        method.MethodKind switch
        {
            MethodKind.Constructor or MethodKind.StaticConstructor => method.ContainingType.Name
                + " constructor",
            MethodKind.PropertyGet or MethodKind.PropertySet => method.AssociatedSymbol?.Name
                + "."
                + (method.MethodKind == MethodKind.PropertyGet ? "get" : "set"),
            _ => method.Name,
        };

    internal static string Format(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);
}
