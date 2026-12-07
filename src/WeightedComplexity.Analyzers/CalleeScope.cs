namespace WeightedComplexity.Analyzers;

internal enum CalleeScope
{
    /// <summary>Only private methods of the same type are followed (the "extract method" pattern).</summary>
    Private,

    /// <summary>Every method declared in the same type is followed.</summary>
    All,
}
