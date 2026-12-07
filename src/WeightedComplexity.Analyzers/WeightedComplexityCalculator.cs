using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;

namespace WeightedComplexity.Analyzers;

/// <summary>Weighted complexity of the methods of one type: Own(m) plus weighted callees.</summary>
internal sealed class WeightedComplexityCalculator
{
    private readonly IReadOnlyDictionary<IMethodSymbol, MethodData> _methods;
    private readonly IReadOnlyDictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>> _graph;
    private readonly IReadOnlyDictionary<IMethodSymbol, int> _callerCount;
    private readonly WeightedComplexityOptions _options;
    private readonly Dictionary<IMethodSymbol, Dictionary<int, double>> _cache = new(
        SymbolEqualityComparer.Default
    );

    public WeightedComplexityCalculator(
        IReadOnlyDictionary<IMethodSymbol, MethodData> methods,
        IReadOnlyDictionary<IMethodSymbol, ImmutableArray<IMethodSymbol>> graph,
        IReadOnlyDictionary<IMethodSymbol, int> callerCount,
        WeightedComplexityOptions options
    )
    {
        _methods = methods;
        _graph = graph;
        _callerCount = callerCount;
        _options = options;
    }

    public (double Total, string Breakdown) Evaluate(IMethodSymbol root)
    {
        var path = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { root };
        var own = _methods[root].Own;
        var total = (double)own;
        var parts = new StringBuilder("own ").Append(own);

        if (_options.MaxDepth >= 1)
        {
            foreach (var callee in _graph[root])
            {
                var weight = _options.WeightAtDepth(1);
                var share = Share(callee);
                var calleeTotal = Effective(callee, 1, path);
                var contribution = weight * share * calleeTotal;
                if (contribution <= 0)
                {
                    continue;
                }

                total += contribution;
                parts
                    .Append(" + ")
                    .Append(callee.Name)
                    .Append(' ')
                    .Append(WeightedCognitiveComplexityAnalyzer.Format(contribution))
                    .Append(" (")
                    .Append(WeightedCognitiveComplexityAnalyzer.Format(calleeTotal))
                    .Append(" x")
                    .Append(WeightedCognitiveComplexityAnalyzer.Format(weight));
                if (share < 1)
                {
                    parts.Append(", shared by ").Append(_callerCount[callee]).Append(" callers");
                }

                parts.Append(')');
            }
        }

        return (total, parts.ToString());
    }

    /// <summary>Own complexity of <paramref name="method"/> plus its weighted callees, seen at <paramref name="depth"/>.</summary>
    private double Effective(IMethodSymbol method, int depth, HashSet<IMethodSymbol> path) =>
        EffectiveCore(method, depth, path).Value;

    /// <summary>
    /// Results that did not cut a cycle depend only on (method, depth), so they are cached.
    /// That keeps <c>max_depth = all</c> cheap when many methods share the same helpers.
    /// </summary>
    private (double Value, bool CutCycle) EffectiveCore(
        IMethodSymbol method,
        int depth,
        HashSet<IMethodSymbol> path
    )
    {
        if (!path.Add(method))
        {
            return (0, true); // cycle: recursion is already +1 in Own
        }

        if (
            _cache.TryGetValue(method, out var byDepth)
            && byDepth.TryGetValue(depth, out var cached)
        )
        {
            path.Remove(method);
            return (cached, false);
        }

        double total = _methods[method].Own;
        var cutCycle = false;
        if (depth < _options.MaxDepth)
        {
            var weight = _options.WeightAtDepth(depth + 1);
            foreach (var callee in _graph[method])
            {
                var (value, calleeCutCycle) = EffectiveCore(callee, depth + 1, path);
                total += weight * Share(callee) * value;
                cutCycle |= calleeCutCycle;
            }
        }

        path.Remove(method);
        if (!cutCycle)
        {
            if (byDepth is null)
            {
                _cache[method] = byDepth = [];
            }

            byDepth[depth] = total;
        }

        return (total, cutCycle);
    }

    private double Share(IMethodSymbol callee) =>
        _options.DivideByCallerCount && _callerCount.TryGetValue(callee, out var n) && n > 1
            ? 1d / n
            : 1d;
}
