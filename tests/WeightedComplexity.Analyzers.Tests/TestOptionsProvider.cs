using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WeightedComplexity.Analyzers.Tests;

/// <summary>Hands the same <see cref="TestOptions"/> to every file.</summary>
internal sealed class TestOptionsProvider(IReadOnlyDictionary<string, string> values)
    : AnalyzerConfigOptionsProvider
{
    private readonly TestOptions _options = new(values);

    public override AnalyzerConfigOptions GlobalOptions => _options;

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
}
