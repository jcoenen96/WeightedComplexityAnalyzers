using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace WeightedComplexity.Analyzers;

/// <summary>
/// Computes the "own" cognitive complexity of one method body, following the rules of
/// SonarSource's Cognitive Complexity (rule S3776), and collects the methods it references.
///
/// Increments:
///   +1 + nesting : if, ternary ?:, switch (statement and expression), for, foreach, while, do, catch
///   +1           : else if, else, goto, each sequence of the same logical operator (&amp;&amp; / ||),
///                  direct recursion
/// Nesting level goes up inside: if/else bodies, ternaries, switches, loops, catch blocks,
/// lambdas, anonymous methods and local functions.
/// </summary>
internal sealed class CognitiveComplexityWalker : CSharpSyntaxWalker
{
    private readonly SemanticModel _model;
    private readonly IMethodSymbol? _self;
    private readonly CancellationToken _cancellationToken;
    private readonly HashSet<SyntaxNode> _ignoredLogicalOperations = [];
    private int _nesting;

    public CognitiveComplexityWalker(
        SemanticModel model,
        IMethodSymbol? self,
        CancellationToken cancellationToken
    )
    {
        _model = model;
        _self = self?.OriginalDefinition;
        _cancellationToken = cancellationToken;
    }

    public int Complexity { get; private set; }

    /// <summary>Every method (not local function) referenced from the body: calls and method groups.</summary>
    public HashSet<IMethodSymbol> ReferencedMethods { get; } = new(SymbolEqualityComparer.Default);

    public static CognitiveComplexityWalker Run(
        SyntaxNode? body,
        SemanticModel model,
        IMethodSymbol? self,
        CancellationToken cancellationToken
    )
    {
        var walker = new CognitiveComplexityWalker(model, self, cancellationToken);
        if (body is not null)
        {
            walker.Visit(body);
        }

        return walker;
    }

    public override void Visit(SyntaxNode? node)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        base.Visit(node);
    }

    // ---------- structural increments ----------

    public override void VisitIfStatement(IfStatementSyntax node)
    {
        var isElseIf = node.Parent is ElseClauseSyntax;
        Complexity += isElseIf ? 1 : 1 + _nesting;

        Visit(node.Condition);
        VisitNested(node.Statement);

        if (node.Else is null)
        {
            return;
        }

        if (node.Else.Statement is IfStatementSyntax elseIf)
        {
            // "else if" is handled by the nested VisitIfStatement (+1, no nesting penalty)
            Visit(elseIf);
        }
        else
        {
            Complexity += 1; // else
            VisitNested(node.Else.Statement);
        }
    }

    public override void VisitConditionalExpression(ConditionalExpressionSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitConditionalExpression(node));
    }

    public override void VisitSwitchStatement(SwitchStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitSwitchStatement(node));
    }

    public override void VisitSwitchExpression(SwitchExpressionSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitSwitchExpression(node));
    }

    public override void VisitForStatement(ForStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitForStatement(node));
    }

    public override void VisitForEachStatement(ForEachStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitForEachStatement(node));
    }

    public override void VisitForEachVariableStatement(ForEachVariableStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitForEachVariableStatement(node));
    }

    public override void VisitWhileStatement(WhileStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitWhileStatement(node));
    }

    public override void VisitDoStatement(DoStatementSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitDoStatement(node));
    }

    public override void VisitCatchClause(CatchClauseSyntax node)
    {
        Complexity += 1 + _nesting;
        VisitNested(() => base.VisitCatchClause(node));
    }

    public override void VisitGotoStatement(GotoStatementSyntax node)
    {
        Complexity += 1;
        base.VisitGotoStatement(node);
    }

    // ---------- nesting only ----------

    public override void VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) =>
        VisitNested(() => base.VisitSimpleLambdaExpression(node));

    public override void VisitParenthesizedLambdaExpression(
        ParenthesizedLambdaExpressionSyntax node
    ) => VisitNested(() => base.VisitParenthesizedLambdaExpression(node));

    public override void VisitAnonymousMethodExpression(AnonymousMethodExpressionSyntax node) =>
        VisitNested(() => base.VisitAnonymousMethodExpression(node));

    public override void VisitLocalFunctionStatement(LocalFunctionStatementSyntax node) =>
        VisitNested(() => base.VisitLocalFunctionStatement(node));

    // ---------- logical operator sequences ----------

    public override void VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        var kind = node.Kind();
        if (
            (kind == SyntaxKind.LogicalAndExpression || kind == SyntaxKind.LogicalOrExpression)
            && !_ignoredLogicalOperations.Contains(node)
        )
        {
            // One point per run of the same operator: "and, and" scores 1, "and, or" scores 2.
            if (!Unparenthesize(node.Left).IsKind(kind))
            {
                Complexity += 1;
            }

            var right = Unparenthesize(node.Right);
            if (right.IsKind(kind))
            {
                _ignoredLogicalOperations.Add(right);
            }
        }

        base.VisitBinaryExpression(node);
    }

    // ---------- references / recursion ----------

    public override void VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        if (
            _self is not null
            && _model.GetSymbolInfo(node, _cancellationToken).Symbol is IMethodSymbol target
            && SymbolEqualityComparer.Default.Equals(target.OriginalDefinition, _self)
        )
        {
            Complexity += 1; // recursion
        }

        base.VisitInvocationExpression(node);
    }

    public override void VisitIdentifierName(IdentifierNameSyntax node)
    {
        RecordMethodReference(node);
        base.VisitIdentifierName(node);
    }

    public override void VisitGenericName(GenericNameSyntax node)
    {
        RecordMethodReference(node);
        base.VisitGenericName(node);
    }

    private void RecordMethodReference(SimpleNameSyntax node)
    {
        var info = _model.GetSymbolInfo(node, _cancellationToken);
        var symbol = info.Symbol as IMethodSymbol;
        if (symbol is null && info.CandidateSymbols.Length == 1)
        {
            symbol = info.CandidateSymbols[0] as IMethodSymbol;
        }

        if (symbol is null || symbol.MethodKind != MethodKind.Ordinary)
        {
            return;
        }

        var normalized = Normalize(symbol);
        if (
            !SymbolEqualityComparer.Default.Equals(
                normalized,
                _self is null ? null : Normalize(_self)
            )
        )
        {
            ReferencedMethods.Add(normalized);
        }
    }

    /// <summary>Maps generic instantiations and partial implementations to one canonical symbol.</summary>
    internal static IMethodSymbol Normalize(IMethodSymbol method)
    {
        var definition = method.OriginalDefinition;
        return definition.PartialDefinitionPart ?? definition;
    }

    // ---------- helpers ----------

    private void VisitNested(SyntaxNode node)
    {
        _nesting++;
        Visit(node);
        _nesting--;
    }

    private void VisitNested(System.Action visit)
    {
        _nesting++;
        visit();
        _nesting--;
    }

    private static SyntaxNode Unparenthesize(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }
}
