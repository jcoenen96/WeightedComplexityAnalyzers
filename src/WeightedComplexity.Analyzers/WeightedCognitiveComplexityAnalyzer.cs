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
        if (GetDeclaredBody(context) is not { } declared)
        {
            return;
        }

        var symbol = declared.Symbol;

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
            declared.Body,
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
        methods[key] = new MethodData(key, walker.Complexity, callees, declared.Location);
    }

    /// <summary>The symbol, code and report location of a declaration, or null when it has no code.</summary>
    private static DeclaredMethodBody? GetDeclaredBody(SyntaxNodeAnalysisContext context) =>
        context.Node switch
        {
            BaseMethodDeclarationSyntax method => FromMethod(method, context),
            AccessorDeclarationSyntax accessor => FromAccessor(accessor, context),
            BasePropertyDeclarationSyntax property => FromExpressionBodiedProperty(
                property,
                context
            ),
            _ => null,
        };

    /// <summary>Methods, constructors, destructors and operators; null for abstract, extern and partial definitions.</summary>
    private static DeclaredMethodBody? FromMethod(
        BaseMethodDeclarationSyntax method,
        SyntaxNodeAnalysisContext context
    ) =>
        Create(
            context.SemanticModel.GetDeclaredSymbol(method, context.CancellationToken),
            (SyntaxNode?)method.Body ?? method.ExpressionBody,
            NameLocation(method)
        );

    /// <summary>get / set / init / add / remove with code; null for auto-properties.</summary>
    private static DeclaredMethodBody? FromAccessor(
        AccessorDeclarationSyntax accessor,
        SyntaxNodeAnalysisContext context
    ) =>
        Create(
            context.SemanticModel.GetDeclaredSymbol(accessor, context.CancellationToken),
            (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody,
            accessor.Keyword.GetLocation()
        );

    /// <summary>Only "int X => expr;" style: accessors with bodies are visited on their own.</summary>
    private static DeclaredMethodBody? FromExpressionBodiedProperty(
        BasePropertyDeclarationSyntax property,
        SyntaxNodeAnalysisContext context
    ) =>
        context.SemanticModel.GetDeclaredSymbol(property, context.CancellationToken)
            is IPropertySymbol { GetMethod: { } getter }
            ? Create(getter, ExpressionBody(property), NameLocation(property))
            : null;

    private static DeclaredMethodBody? Create(
        IMethodSymbol? symbol,
        SyntaxNode? body,
        Location location
    ) =>
        symbol is not null && body is not null
            ? new DeclaredMethodBody(symbol, body, location)
            : null;

    private static ArrowExpressionClauseSyntax? ExpressionBody(
        BasePropertyDeclarationSyntax property
    ) =>
        property switch
        {
            PropertyDeclarationSyntax p => p.ExpressionBody,
            IndexerDeclarationSyntax i => i.ExpressionBody,
            _ => null,
        };

    private static Location NameLocation(BaseMethodDeclarationSyntax method) =>
        method switch
        {
            MethodDeclarationSyntax m => m.Identifier.GetLocation(),
            ConstructorDeclarationSyntax c => c.Identifier.GetLocation(),
            DestructorDeclarationSyntax d => d.Identifier.GetLocation(),
            OperatorDeclarationSyntax o => o.OperatorToken.GetLocation(),
            ConversionOperatorDeclarationSyntax c => c.Type.GetLocation(),
            _ => method.GetLocation(),
        };

    private static Location NameLocation(BasePropertyDeclarationSyntax property) =>
        property switch
        {
            PropertyDeclarationSyntax p => p.Identifier.GetLocation(),
            IndexerDeclarationSyntax i => i.ThisKeyword.GetLocation(),
            _ => property.GetLocation(),
        };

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

        var options = ReadOptions(context, type);
        var graph = BuildCallGraph(methods, options);
        var callerCount = CountCallers(graph);
        var calculator = new WeightedComplexityCalculator(methods, graph, callerCount, options);

        foreach (var method in methods.Values)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (ShouldCheck(method.Symbol, callerCount, options))
            {
                ReportIfTooComplex(context, calculator, method, options);
            }
        }
    }

    /// <summary>Settings from the .editorconfig of the first file that declares the type.</summary>
    private static WeightedComplexityOptions ReadOptions(
        SymbolAnalysisContext context,
        INamedTypeSymbol type
    )
    {
        var tree = type.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree;
        return tree is null
            ? WeightedComplexityOptions.Default
            : WeightedComplexityOptions.Read(
                context.Options.AnalyzerConfigOptionsProvider.GetOptions(tree)
            );
    }

    /// <summary>Only edges that stay inside the analyzed type and match the configured scope.</summary>
    private static Dictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>> BuildCallGraph(
        ConcurrentDictionary<IMethodSymbol, MethodData> methods,
        WeightedComplexityOptions options
    )
    {
        var graph = new Dictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>>(
            SymbolEqualityComparer.Default
        );
        foreach (var method in methods.Values)
        {
            graph[method.Symbol] = method
                .Callees.Where(c => methods.ContainsKey(c) && InScope(c, options))
                .ToImmutableArray();
        }

        return graph;
    }

    /// <summary>For every called method: how many methods of the type call it.</summary>
    private static Dictionary<IMethodSymbol, int> CountCallers(
        Dictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>> graph
    )
    {
        var callerCount = new Dictionary<IMethodSymbol, int>(SymbolEqualityComparer.Default);
        foreach (var callee in graph.Values.SelectMany(c => c))
        {
            callerCount.TryGetValue(callee, out var count);
            callerCount[callee] = count + 1;
        }

        return callerCount;
    }

    /// <summary>
    /// With report_on = entry_points: non-private methods, and private methods nothing in the
    /// type calls. A called private helper is reported through its caller instead.
    /// </summary>
    private static bool ShouldCheck(
        IMethodSymbol method,
        Dictionary<IMethodSymbol, int> callerCount,
        WeightedComplexityOptions options
    ) =>
        options.ReportOn == ReportOn.All
        || method.DeclaredAccessibility != Accessibility.Private
        || !callerCount.ContainsKey(method);

    private static void ReportIfTooComplex(
        SymbolAnalysisContext context,
        WeightedComplexityCalculator calculator,
        MethodData method,
        WeightedComplexityOptions options
    )
    {
        var (total, breakdown) = calculator.Evaluate(method.Symbol);
        if (total <= options.Threshold)
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                Rule,
                method.Location,
                DisplayName(method.Symbol),
                Format(total),
                options.Threshold,
                breakdown
            )
        );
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
