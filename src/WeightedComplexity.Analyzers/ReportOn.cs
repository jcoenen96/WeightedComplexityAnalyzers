namespace WeightedComplexity.Analyzers;

internal enum ReportOn
{
    /// <summary>Non-private methods, and private methods nobody in the type calls.</summary>
    EntryPoints,

    /// <summary>Every method that exceeds the threshold.</summary>
    All,
}
