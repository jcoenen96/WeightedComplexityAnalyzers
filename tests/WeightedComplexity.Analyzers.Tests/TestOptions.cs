using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WeightedComplexity.Analyzers.Tests;

/// <summary>In-memory .editorconfig values for one test run.</summary>
internal sealed class TestOptions(IReadOnlyDictionary<string, string> values)
    : AnalyzerConfigOptions
{
    public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
        values.TryGetValue(key, out value);
}
