using Microsoft.CodeAnalysis;
using static WeightedComplexity.Analyzers.Tests.AnalyzerHarness;

namespace WeightedComplexity.Analyzers.Tests;

public class WeightedComplexityTests
{
    /// <summary>A (own 10) -> B (own 12) -> C (own 8). A = 10 + 0.5 * (12 + 0.75 * 8) = 19.</summary>
    private static readonly string Abc = $$"""
        public class Service
        {
            public void A(int x) { {{Ifs(10)}} B(x); }
            private void B(int x) { {{Ifs(12)}} C(x); }
            private void C(int x) { {{Ifs(8)}} }
        }
        """;

    private static string Message(Diagnostic d) =>
        d.GetMessage(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The one diagnostic reported on <paramref name="method"/>.</summary>
    private static Diagnostic For(IEnumerable<Diagnostic> diagnostics, string method) =>
        Assert.Single(diagnostics, d =>
            Message(d).StartsWith($"'{method}' ", StringComparison.Ordinal)
        );

    private static bool IsReported(IEnumerable<Diagnostic> diagnostics, string method) =>
        diagnostics.Any(d => Message(d).StartsWith($"'{method}' ", StringComparison.Ordinal));

    [Fact]
    public async Task Abc_example_reports_19_on_A()
    {
        var d = For(await RunAsync(Abc), "A");
        Assert.Equal("CCX001", d.Id);
        Assert.Equal(
            "A",
            (await d.Location.SourceTree!.GetTextAsync()).ToString(d.Location.SourceSpan)
        );
        Assert.Contains("weighted cognitive complexity of 19 (threshold 15)", Message(d));
        Assert.Contains("own 10 + B 9 (18 x0.5)", Message(d));
    }

    [Fact]
    public async Task By_default_every_method_is_checked_helpers_included()
    {
        // B = 12 + 0.5 * 8 = 16 is too complex on its own; C = 8 is fine.
        var diagnostics = await RunAsync(Abc);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains("of 16 (", Message(For(diagnostics, "B")));
        Assert.False(IsReported(diagnostics, "C"));
    }

    [Fact]
    public async Task Report_on_entry_points_only_reports_the_entry_point()
    {
        var d = Assert.Single(await RunAsync(Abc, ("report_on", "entry_points")));
        Assert.Contains("'A' has a weighted cognitive complexity of 19", Message(d));
    }

    [Fact]
    public async Task Report_on_entry_points_can_hide_a_complex_helper()
    {
        var source = $$"""
            public class S
            {
                public void M(int x) { Helper(x); }
                private void Helper(int x) { {{Ifs(20)}} }
            }
            """;

        // M = 0.5 * 20 = 10: fine. Helper = 20: only seen when every method is checked.
        Assert.Empty(await RunAsync(source, ("report_on", "entry_points")));
        Assert.Contains("of 20 (", Message(For(await RunAsync(source), "Helper")));
    }

    [Theory]
    [InlineData(15, false)] // Sonar default: 15 is still fine
    [InlineData(16, true)]
    public async Task Single_method_uses_sonar_default_threshold(int complexity, bool reported)
    {
        var source = $$"""public class S { public void M(int x) { {{Ifs(complexity)}} } }""";
        var diagnostics = await RunAsync(source);
        Assert.Equal(reported, diagnostics.Length == 1);
    }

    [Fact]
    public async Task Splitting_a_method_does_not_hide_its_complexity()
    {
        // 32 in one method, split into two private halves of 16: Sonar would only flag the halves.
        var split = $$"""
            public class S
            {
                public void M(int x) { Part1(x); Part2(x); }
                private void Part1(int x) { {{Ifs(16)}} }
                private void Part2(int x) { {{Ifs(16)}} }
            }
            """;

        var diagnostics = await RunAsync(split);
        Assert.Contains("of 16 (", Message(For(diagnostics, "M"))); // 0.5*16 + 0.5*16
        Assert.True(IsReported(diagnostics, "Part1"));
        Assert.True(IsReported(diagnostics, "Part2"));
    }

    [Fact]
    public async Task Split_method_over_threshold_is_reported()
    {
        var split = $$"""
            public class S
            {
                public void M(int x) { {{Ifs(4)}} Part1(x); Part2(x); }
                private void Part1(int x) { {{Ifs(12)}} }
                private void Part2(int x) { {{Ifs(12)}} }
            }
            """;

        var d = Assert.Single(await RunAsync(split));
        Assert.Contains("of 16 (", Message(d)); // 4 + 6 + 6
    }

    [Fact]
    public async Task Deeper_levels_get_higher_weights()
    {
        // M -> L1 -> L2 -> L3, each own 8:  L3 = 8, L2 = 8 + .875*8 = 15, L1 = 8 + .75*15 = 19.25, M = 8 + .5*19.25 = 17.625
        var source = $$"""
            public class S
            {
                public void M(int x) { {{Ifs(8)}} L1(x); }
                private void L1(int x) { {{Ifs(8)}} L2(x); }
                private void L2(int x) { {{Ifs(8)}} L3(x); }
                private void L3(int x) { {{Ifs(8)}} }
            }
            """;

        var d = Assert.Single(await RunAsync(source));
        Assert.Contains("of 17.63 (", Message(d));
    }

    [Fact]
    public async Task Shared_helper_is_divided_between_its_callers()
    {
        var source = $$"""
            public class S
            {
                public void A(int x) { {{Ifs(14)}} Helper(x); }
                public void B(int x) { {{Ifs(14)}} Helper(x); }
                private void Helper(int x) { {{Ifs(8)}} }
            }
            """;

        // 14 + 0.5 * 8 / 2 = 16 each
        var diagnostics = await RunAsync(source);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, d => Assert.Contains("of 16 (", Message(d)));
        Assert.Contains("shared by 2 callers", Message(diagnostics[0]));
    }

    [Fact]
    public async Task Sharing_division_can_be_switched_off()
    {
        var source = $$"""
            public class S
            {
                public void A(int x) { {{Ifs(14)}} Helper(x); }
                public void B(int x) { {{Ifs(14)}} Helper(x); }
                private void Helper(int x) { {{Ifs(8)}} }
            }
            """;

        var diagnostics = await RunAsync(source, ("divide_by_caller_count", "false"));
        Assert.All(diagnostics, d => Assert.Contains("of 18 (", Message(d)));
    }

    [Fact]
    public async Task Threshold_is_configurable()
    {
        Assert.Empty(await RunAsync(Abc, ("threshold", "19")));
        Assert.Single(await RunAsync(Abc, ("threshold", "18")));
    }

    [Fact]
    public async Task Invalid_option_values_keep_the_defaults()
    {
        var d = For(
            await RunAsync(
                Abc,
                ("threshold", "-3"),
                ("first_level_discount", "lots"),
                ("discount_decay", "-1"),
                ("max_depth", "deep"),
                ("divide_by_caller_count", "maybe"),
                ("callee_scope", "public"),
                ("report_on", " ")
            ),
            "A"
        );
        Assert.Contains("of 19 (threshold 15)", Message(d));
    }

    [Fact]
    public async Task Option_keywords_ignore_case_dashes_and_spaces()
    {
        var source = $$"""
            public class S
            {
                public void M(int x) { Helper(x); }
                private void Helper(int x) { {{Ifs(20)}} }
            }
            """;

        var d = Assert.Single(
            await RunAsync(source, ("report_on", " Entry-Points "), ("threshold", " 9 "))
        );
        Assert.Contains("'M'", Message(d));
    }

    [Fact]
    public async Task Flat_weighting_with_discount_decay_1()
    {
        // weights 0.5, 0.5: A = 10 + 0.5 * (12 + 0.5 * 8) = 18
        var d = For(await RunAsync(Abc, ("discount_decay", "1")), "A");
        Assert.Contains("of 18 (", Message(d));
    }

    [Fact]
    public async Task First_level_discount_is_configurable()
    {
        // discount 0 => helpers count fully: 10 + 12 + 8 = 30
        var d = For(await RunAsync(Abc, ("first_level_discount", "0")), "A");
        Assert.Contains("of 30 (", Message(d));
    }

    [Fact]
    public async Task Max_depth_limits_how_far_calls_are_followed()
    {
        // depth 1: A = 10 + 0.5 * 12 = 16
        var d = For(await RunAsync(Abc, ("max_depth", "1")), "A");
        Assert.Contains("of 16 (", Message(d));
    }

    /// <summary>M -> L1 -> L2 -> … -> L{levels}, every method own 2.</summary>
    private static string Chain(int levels)
    {
        var sb = new System.Text.StringBuilder("public class S {\n");
        sb.Append($$"""public void M(int x) { {{Ifs(2)}} L1(x); }""").Append('\n');
        for (var i = 1; i <= levels; i++)
        {
            var call = i < levels ? $"L{i + 1}(x);" : "";
            sb.Append($$"""private void L{{i}}(int x) { {{Ifs(2)}} {{call}} }""").Append('\n');
        }

        return sb.Append('}').ToString();
    }

    private static double Score(Diagnostic d)
    {
        var text = Message(d);
        var start =
            text.IndexOf("complexity of ", StringComparison.Ordinal) + "complexity of ".Length;
        return double.Parse(
            text[start..text.IndexOf(' ', start)],
            System.Globalization.CultureInfo.InvariantCulture
        );
    }

    [Theory]
    [InlineData("all")]
    [InlineData("ALL")]
    public async Task Max_depth_all_follows_every_call(string value)
    {
        var source = Chain(14);
        var limited = Score(For(await RunAsync(source, ("threshold", "0")), "M")); // default 10
        var unlimited = Score(
            For(await RunAsync(source, ("threshold", "0"), ("max_depth", value)), "M")
        );
        var explicit14 = Score(
            For(await RunAsync(source, ("threshold", "0"), ("max_depth", "14")), "M")
        );

        Assert.True(
            unlimited > limited,
            $"all ({unlimited}) should include more than depth 10 ({limited})"
        );
        Assert.Equal(explicit14, unlimited);
    }

    [Fact]
    public async Task Max_depth_all_equals_default_for_shallow_classes()
    {
        var d = For(await RunAsync(Abc, ("max_depth", "all")), "A");
        Assert.Contains("of 19 (", Message(d));
    }

    [Fact]
    public async Task Max_depth_all_stays_fast_on_densely_connected_classes()
    {
        // 30 private methods where each calls every later one: 2^30 paths without caching.
        const int n = 30;
        var sb = new System.Text.StringBuilder(
            "public class S {\npublic void M(int x) { P0(x); }\n"
        );
        for (var i = 0; i < n; i++)
        {
            var calls = string.Concat(Enumerable.Range(i + 1, n - i - 1).Select(j => $"P{j}(x); "));
            sb.Append($$"""private void P{{i}}(int x) { {{Ifs(1)}} {{calls}} }""").Append('\n');
        }

        sb.Append('}');

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var diagnostics = await RunAsync(sb.ToString(), ("max_depth", "all"), ("threshold", "0"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Contains(diagnostics, d => Message(d).Contains("'M'"));
    }

    [Fact]
    public async Task Public_callees_only_followed_with_callee_scope_all()
    {
        var source = $$"""
            public class S
            {
                public void M(int x) { {{Ifs(10)}} Other(x); }
                public void Other(int x) { {{Ifs(12)}} }
            }
            """;

        Assert.Empty(await RunAsync(source));
        var d = Assert.Single(await RunAsync(source, ("callee_scope", "all")));
        Assert.Contains("'M'", Message(d));
        Assert.Contains("of 16 (", Message(d));
    }

    [Fact]
    public async Task Methods_of_other_types_are_not_followed()
    {
        var source = $$"""
            public class S
            {
                public void M(int x) { {{Ifs(10)}} new Other().Run(x); Helpers.Run(x); }
            }
            public class Other { public void Run(int x) { {{Ifs(12)}} } }
            internal static class Helpers { public static void Run(int x) { {{Ifs(12)}} } }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task Cycles_terminate()
    {
        var source = $$"""
            public class S
            {
                public void M(int x) { {{Ifs(10)}} Ping(x); }
                private void Ping(int x) { {{Ifs(6)}} Pong(x); }
                private void Pong(int x) { {{Ifs(6)}} Ping(x); }
            }
            """;

        // Ping = 6 + .75 * Pong(6 + cycle cut) = 10.5 ; M = 10 + .5 * 10.5 = 15.25
        var d = Assert.Single(await RunAsync(source, ("divide_by_caller_count", "false")));
        Assert.Contains("of 15.25 (", Message(d));
    }

    [Fact]
    public async Task Method_groups_count_as_calls()
    {
        var source = $$"""
            using System.Linq;
            public class S
            {
                public int[] M(int[] xs) { int x = 0; {{Ifs(10)}} return xs.Select(Map).ToArray(); }
                private int Map(int x) { {{Ifs(12)}} return x; }
            }
            """;

        var d = Assert.Single(await RunAsync(source));
        Assert.Contains("of 16 (", Message(d));
    }

    [Fact]
    public async Task Partial_classes_are_analyzed_as_one_type()
    {
        var source = $$"""
            public partial class S
            {
                public void M(int x) { {{Ifs(10)}} Helper(x); }
            }
            public partial class S
            {
                private void Helper(int x) { {{Ifs(12)}} }
            }
            """;

        var d = Assert.Single(await RunAsync(source));
        Assert.Contains("of 16 (", Message(d));
    }

    [Fact]
    public async Task Nested_types_are_separate()
    {
        var source = $$"""
            public class Outer
            {
                public void M(int x) { {{Ifs(10)}} }
                private class Inner
                {
                    public void N(int x) { {{Ifs(16)}} }
                }
            }
            """;

        var d = Assert.Single(await RunAsync(source));
        Assert.Contains("'N'", Message(d));
    }
}
