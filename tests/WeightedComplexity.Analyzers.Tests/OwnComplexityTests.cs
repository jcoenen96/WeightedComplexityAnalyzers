using static WeightedComplexity.Analyzers.Tests.AnalyzerHarness;

namespace WeightedComplexity.Analyzers.Tests;

/// <summary>The per-method score must match SonarQube's Cognitive Complexity (S3776).</summary>
public class OwnComplexityTests
{
    private static int Own(string members, string method = "M") =>
        OwnComplexity("using System; class C { " + members + " }", method);

    [Fact]
    public void Straight_line_code_is_zero() =>
        Assert.Equal(0, Own("int M(int x) { x++; return x * 2; }"));

    [Fact]
    public void Sum_of_primes_from_the_sonar_white_paper_is_7() =>
        Assert.Equal(
            7,
            Own(
                """
                int M(int max)
                {
                    int total = 0;
                    for (int i = 1; i <= max; ++i)      // +1
                    {
                        for (int j = 2; j < i; ++j)     // +2 (nesting 1)
                        {
                            if (i % j == 0)             // +3 (nesting 2)
                            {
                                goto next;              // +1
                            }
                        }
                        total += i;
                        next:;
                    }
                    return total;
                }
                """
            )
        );

    [Fact]
    public void Switch_counts_once() =>
        Assert.Equal(
            1,
            Own(
                """
                string M(int n)
                {
                    switch (n)
                    {
                        case 1: return "one";
                        case 2: return "a couple";
                        case 3: return "a few";
                        default: return "lots";
                    }
                }
                """
            )
        );

    [Fact]
    public void If_else_if_else_is_3() =>
        Assert.Equal(
            3,
            Own(
                """
                int M(int x)
                {
                    if (x > 0) { return 1; }        // +1
                    else if (x < 0) { return -1; }  // +1
                    else { return 0; }              // +1
                }
                """
            )
        );

    [Fact]
    public void Nesting_is_penalized() =>
        Assert.Equal(
            7,
            Own(
                """
                void M(bool a, bool b, bool c, int[] xs)
                {
                    if (a)                       // +1
                    {
                        foreach (var x in xs)    // +2
                        {
                            if (b && c) { }      // +3, && +1
                        }
                    }
                }
                """
            )
        );

    [Theory]
    [InlineData("a && b && c", 1)]
    [InlineData("a && b || c", 2)]
    [InlineData("a && b && c || d", 2)]
    [InlineData("a && (b && c)", 1)]
    public void Logical_operator_sequences(string condition, int expected) =>
        Assert.Equal(expected, Own($"bool M(bool a, bool b, bool c, bool d) => {condition};"));

    [Fact]
    public void Ternary_inside_if_gets_nesting() =>
        Assert.Equal(3, Own("int M(bool a, bool b) { if (a) { return b ? 1 : 2; } return 0; }"));

    [Fact]
    public void Lambda_increases_nesting() =>
        Assert.Equal(2, Own("void M(bool a) { Action act = () => { if (a) { } }; act(); }"));

    [Fact]
    public void Local_function_is_part_of_the_method() =>
        Assert.Equal(
            2,
            Own("int M(bool a) { return Local(); int Local() { if (a) { return 1; } return 0; } }")
        );

    [Fact]
    public void Catch_clauses_count() =>
        Assert.Equal(
            4,
            Own(
                """
                void M(bool x)
                {
                    try { }
                    catch (ArgumentException) { if (x) { } }   // +1, if +2
                    catch (Exception) { }                      // +1
                }
                """
            )
        );

    [Fact]
    public void Recursion_counts_one() =>
        Assert.Equal(2, Own("int M(int n) => n <= 1 ? 1 : n * M(n - 1);"));

    [Fact]
    public void Switch_expression_and_loops() =>
        Assert.Equal(
            4,
            Own(
                """
                int M(int n)
                {
                    var r = 0;
                    while (n > 0)                                // +1
                    {
                        r += n switch { 1 => 1, _ => 2 };        // +2
                        n--;
                    }
                    do { n++; } while (n < 3);                   // +1
                    return r;
                }
                """
            )
        );
}
