using System;
using System.Globalization;
using Microsoft.CodeAnalysis.Diagnostics;

namespace WeightedComplexity.Analyzers;

internal enum CalleeScope
{
    /// <summary>Only private methods of the same type are followed (the "extract method" pattern).</summary>
    Private,

    /// <summary>Every method declared in the same type is followed.</summary>
    All,
}

internal enum ReportOn
{
    /// <summary>Non-private methods, and private methods nobody in the type calls.</summary>
    EntryPoints,

    /// <summary>Every method that exceeds the threshold.</summary>
    All,
}

/// <summary>
/// Settings read from .editorconfig / .globalconfig. All keys start with
/// <c>dotnet_analyzer_diagnostic.category-WeightedComplexity.</c>.
/// </summary>
internal sealed class WeightedComplexityOptions
{
    public const string Prefix = "dotnet_analyzer_diagnostic.category-WeightedComplexity.";

    /// <summary>Same default as SonarQube rule S3776 for C#.</summary>
    public const int DefaultThreshold = 15;

    public static readonly WeightedComplexityOptions Default = new();

    /// <summary>Issue is raised when the weighted complexity is strictly greater than this.</summary>
    public int Threshold { get; private set; } = DefaultThreshold;

    /// <summary>How much is taken off a directly called method (depth 1). 0.5 => it counts for 50%.</summary>
    public double FirstLevelDiscount { get; private set; } = 0.5;

    /// <summary>
    /// Factor applied to the discount at every further level. 0.5 => discounts 1/2, 1/4, 1/8 …,
    /// so weights 0.5, 0.75, 0.875 …  Use 1 for a flat weight at every level.
    /// </summary>
    public double DiscountDecay { get; private set; } = 0.5;

    /// <summary><c>max_depth = all</c>: follow every call in the class (cycles are still cut).</summary>
    public const int Unlimited = int.MaxValue;

    /// <summary>Stop following calls deeper than this. <see cref="Unlimited"/> follows everything.</summary>
    public int MaxDepth { get; private set; } = 10;

    /// <summary>
    /// When a private helper is called by N different methods of the type, each caller only
    /// gets 1/N of it (genuine reuse is not punished).
    /// </summary>
    public bool DivideByCallerCount { get; private set; } = true;

    public CalleeScope CalleeScope { get; private set; } = CalleeScope.Private;

    public ReportOn ReportOn { get; private set; } = ReportOn.EntryPoints;

    /// <summary>Weight of a callee found at the given depth (1 = called directly by the reported method).</summary>
    public double WeightAtDepth(int depth)
    {
        if (depth <= 0)
        {
            return 1d;
        }

        var discount = FirstLevelDiscount * Math.Pow(DiscountDecay, depth - 1);
        return Clamp01(1d - discount);
    }

    /// <summary>Reads every setting; missing or invalid values keep their default.</summary>
    public static WeightedComplexityOptions Read(AnalyzerConfigOptions options)
    {
        var defaults = Default;
        return new WeightedComplexityOptions
        {
            Threshold = ReadNonNegativeInt(options, "threshold") ?? defaults.Threshold,
            FirstLevelDiscount = Clamp01(
                ReadDouble(options, "first_level_discount") ?? defaults.FirstLevelDiscount
            ),
            DiscountDecay = ReadNonNegativeDouble(options, "discount_decay")
                ?? defaults.DiscountDecay,
            MaxDepth = ReadMaxDepth(options) ?? defaults.MaxDepth,
            DivideByCallerCount = ReadBool(options, "divide_by_caller_count")
                ?? defaults.DivideByCallerCount,
            CalleeScope = ParseCalleeScope(ReadKeyword(options, "callee_scope"))
                ?? defaults.CalleeScope,
            ReportOn = ParseReportOn(ReadKeyword(options, "report_on")) ?? defaults.ReportOn,
        };
    }

    private static int? ReadMaxDepth(AnalyzerConfigOptions options) =>
        ReadKeyword(options, "max_depth") == "all"
            ? Unlimited
            : ReadNonNegativeInt(options, "max_depth");

    private static CalleeScope? ParseCalleeScope(string? keyword) =>
        keyword switch
        {
            "all" => CalleeScope.All,
            "private" => CalleeScope.Private,
            _ => null,
        };

    private static ReportOn? ParseReportOn(string? keyword) =>
        keyword switch
        {
            "all" => ReportOn.All,
            "entry_points" => ReportOn.EntryPoints,
            _ => null,
        };

    private static int? ReadNonNegativeInt(AnalyzerConfigOptions options, string key) =>
        int.TryParse(
            ReadText(options, key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value
        )
        && value >= 0
            ? value
            : null;

    private static double? ReadDouble(AnalyzerConfigOptions options, string key) =>
        double.TryParse(
            ReadText(options, key),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;

    private static double? ReadNonNegativeDouble(AnalyzerConfigOptions options, string key) =>
        ReadDouble(options, key) is { } value && value >= 0 ? value : null;

    private static bool? ReadBool(AnalyzerConfigOptions options, string key) =>
        bool.TryParse(ReadText(options, key), out var value) ? value : null;

    /// <summary>The value lower-cased with '-' as '_', so "Entry-Points" matches "entry_points".</summary>
    private static string? ReadKeyword(AnalyzerConfigOptions options, string key) =>
        ReadText(options, key) is { } text ? Normalize(text) : null;

    /// <summary>The trimmed value, or null when the key is missing or empty.</summary>
    private static string? ReadText(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(Prefix + key, out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim()
            : null;

    private static string Normalize(string text) =>
        text.Trim().ToLowerInvariant().Replace('-', '_');

    private static double Clamp01(double value) => Math.Max(0d, Math.Min(1d, value));
}
