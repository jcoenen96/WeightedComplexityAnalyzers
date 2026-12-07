using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WeightedComplexity.Analyzers.Tests;

/// <summary>Compiles a snippet in memory and runs the analyzer with the given .editorconfig values.</summary>
internal static class AnalyzerHarness
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToImmutableArray()
    );

    public static CSharpCompilation Compile(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Latest)
        );
        var compilation = CSharpCompilation.Create(
            "Test",
            [tree],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var errors = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(
            errors.Count == 0,
            "Test source does not compile:\n" + string.Join("\n", errors)
        );
        return compilation;
    }

    public static async Task<ImmutableArray<Diagnostic>> RunAsync(
        string source,
        params (string Key, string Value)[] options
    )
    {
        var compilation = Compile(source);
        var provider = new TestOptionsProvider(
            options.ToDictionary(
                o => WeightedComplexityOptions.Prefix + o.Key,
                o => o.Value,
                StringComparer.OrdinalIgnoreCase
            )
        );
        var analyzerOptions = new AnalyzerOptions([], provider);

        var diagnostics = await compilation
            .WithAnalyzers([new WeightedCognitiveComplexityAnalyzer()], analyzerOptions)
            .GetAnalyzerDiagnosticsAsync();

        return diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ToImmutableArray();
    }

    /// <summary>Own (Sonar) complexity of the method with the given name.</summary>
    public static int OwnComplexity(string source, string methodName)
    {
        var compilation = Compile(source);
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var method = tree.GetRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.Text == methodName);
        var symbol = model.GetDeclaredSymbol(method);
        return CognitiveComplexityWalker
            .Run(
                (SyntaxNode?)method.Body ?? method.ExpressionBody,
                model,
                symbol,
                CancellationToken.None
            )
            .Complexity;
    }

    /// <summary>A statement list with exactly <paramref name="count"/> flat ifs (complexity = count).</summary>
    public static string Ifs(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"if (x == {i}) {{ x++; }}\n"));

    private sealed class TestOptions(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
    }

    private sealed class TestOptionsProvider(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptionsProvider
    {
        private readonly TestOptions _options = new(values);

        public override AnalyzerConfigOptions GlobalOptions => _options;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }
}
