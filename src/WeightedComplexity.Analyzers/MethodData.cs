using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace WeightedComplexity.Analyzers;

/// <summary>What the analyzer collected for one method: own complexity, callees and location.</summary>
internal sealed class MethodData
{
    public MethodData(
        IMethodSymbol symbol,
        int own,
        ImmutableArray<IMethodSymbol> callees,
        Location location
    )
    {
        Symbol = symbol;
        Own = own;
        Callees = callees;
        Location = location;
    }

    public IMethodSymbol Symbol { get; }
    public int Own { get; }
    public ImmutableArray<IMethodSymbol> Callees { get; }
    public Location Location { get; }
}
