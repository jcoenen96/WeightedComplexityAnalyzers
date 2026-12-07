using Microsoft.CodeAnalysis;

namespace WeightedComplexity.Analyzers;

/// <summary>A method-like declaration that has code: its symbol, its body and where to report.</summary>
internal sealed class DeclaredMethodBody
{
    public DeclaredMethodBody(IMethodSymbol symbol, SyntaxNode body, Location location)
    {
        Symbol = symbol;
        Body = body;
        Location = location;
    }

    public IMethodSymbol Symbol { get; }
    public SyntaxNode Body { get; }
    public Location Location { get; }
}
