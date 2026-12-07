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

    public static WeightedComplexityOptions Read(AnalyzerConfigOptions options)
    {
        var result = new WeightedComplexityOptions();

        if (
            TryGet(options, "threshold", out var text)
            && int.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var threshold
            )
            && threshold >= 0
        )
        {
            result.Threshold = threshold;
        }

        if (
            TryGet(options, "first_level_discount", out text)
            && TryParseDouble(text, out var discount)
        )
        {
            result.FirstLevelDiscount = Clamp01(discount);
        }

        if (
            TryGet(options, "discount_decay", out text)
            && TryParseDouble(text, out var decay)
            && decay >= 0
        )
        {
            result.DiscountDecay = decay;
        }

        if (TryGet(options, "max_depth", out text))
        {
            if (Normalize(text) == "all")
            {
                result.MaxDepth = Unlimited;
            }
            else if (
                int.TryParse(
                    text,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var depth
                )
                && depth >= 0
            )
            {
                result.MaxDepth = depth;
            }
        }

        if (
            TryGet(options, "divide_by_caller_count", out text)
            && bool.TryParse(text, out var divide)
        )
        {
            result.DivideByCallerCount = divide;
        }

        if (TryGet(options, "callee_scope", out text))
        {
            result.CalleeScope = Normalize(text) switch
            {
                "all" => CalleeScope.All,
                "private" => CalleeScope.Private,
                _ => result.CalleeScope,
            };
        }

        if (TryGet(options, "report_on", out text))
        {
            result.ReportOn = Normalize(text) switch
            {
                "all" => ReportOn.All,
                "entry_points" => ReportOn.EntryPoints,
                _ => result.ReportOn,
            };
        }

        return result;
    }

    private static bool TryGet(AnalyzerConfigOptions options, string key, out string value)
    {
        if (options.TryGetValue(Prefix + key, out var raw) && raw is not null)
        {
            value = raw.Trim();
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string Normalize(string text) =>
        text.Trim().ToLowerInvariant().Replace('-', '_');

    private static double Clamp01(double value) => Math.Max(0d, Math.Min(1d, value));
}
