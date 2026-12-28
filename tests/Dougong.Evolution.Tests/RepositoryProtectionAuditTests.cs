using System;
using System.Linq;
using Dougong.Evolution;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public class RepositoryProtectionAuditTests
{
    [Fact]
    public void Expand_And_Required_IncludeAllDirectDependenciesBeyondContextCap()
    {
        var graph = new RepositoryCallGraph();
        var root = new Site("pkg/entry.py", 1, "dispatch");
        var depA = new Site("pkg/entry.py", 20, "step_alpha");
        var depB = new Site("pkg/entry.py", 30, "step_beta");
        var depC = new Site("pkg/entry.py", 40, "step_gamma");
        var depD = new Site("pkg/helpers.py", 5, "format_out");

        graph.AddFile("pkg/entry.py", new[] { "from .helpers import format_out as fmt_out" });
        graph.AddFile("pkg/helpers.py", Array.Empty<string>());

        graph.Add(root, new[]
        {
            "def dispatch(x):",
            "    step_alpha(x)",
            "    step_beta(x)",
            "    step_gamma(x)",
            "    return fmt_out(x)"
        });
        graph.Add(depA, new[] { "def step_alpha(x): return x" });
        graph.Add(depB, new[] { "def step_beta(x): return x" });
        graph.Add(depC, new[] { "def step_gamma(x): return x" });
        graph.Add(depD, new[] { "def format_out(x): return str(x)" });

        var chosen = graph.Expand(new[] { root }, out var direct);

        Assert.Equal(4, direct.Length);
        Assert.Contains(direct, e => e.Caller == root && e.Callee == depA);
        Assert.Contains(direct, e => e.Caller == root && e.Callee == depB);
        Assert.Contains(direct, e => e.Caller == root && e.Callee == depC);
        Assert.Contains(direct, e => e.Caller == root && e.Callee == depD);
        Assert.True(chosen.Length <= direct.Length);

        var boundary = new RepositoryEditBoundary.Resolution(
            new[] { new SdkDeclarationScope(root.Path, root.Name, root.Line, 10) },
            "unique",
            root.Name);

        var required = RepositoryProtection.Required(new[] { root }, direct, boundary);

        Assert.Equal(new[] { depA, depB, depC, depD }, required);

        var plan = new SdkPatchValidationPlan("repo", "deadbeef", new[] { "pkg/entry.py" }, Array.Empty<SdkRepositoryCheck>())
        {
            NonTargetChecks = required
                .Select((s, i) => new SdkRepositoryCheck($"p{i}", "test", Array.Empty<string>()) { Protects = s })
                .ToArray()
        };

        var ex = Record.Exception(() => RepositoryProtection.Verify(plan, required));
        Assert.Null(ex);
    }

    [Fact]
    public void Expand_SkipsAmbiguousLocalAndImportedCalls()
    {
        var graph = new RepositoryCallGraph();
        var root = new Site("app/main.py", 1, "run");
        var local1 = new Site("app/main.py", 10, "dup");
        var local2 = new Site("app/main.py", 20, "dup");
        var mod1 = new Site("a/util.py", 1, "helper");
        var mod2 = new Site("b/util.py", 1, "helper");

        graph.AddFile("app/main.py", new[] { "from util import helper as h" });
        graph.AddFile("a/util.py", Array.Empty<string>());
        graph.AddFile("b/util.py", Array.Empty<string>());

        graph.Add(root, new[] { "def run():", "    dup()", "    h()" });
        graph.Add(local1, new[] { "def dup(): pass" });
        graph.Add(local2, new[] { "def dup(): pass" });
        graph.Add(mod1, new[] { "def helper(): pass" });
        graph.Add(mod2, new[] { "def helper(): pass" });

        var chosen = graph.Expand(new[] { root }, out var direct);

        Assert.Empty(chosen);
        Assert.Empty(direct);
    }

    [Fact]
    public void Required_SingleChoiceMode_ProtectsEveryAllowedCandidate()
    {
        var c1 = new Site("pkg/a.py", 5, "compute");
        var c2 = new Site("pkg/b.py", 12, "compute");
        var helper = new Site("pkg/c.py", 3, "check");

        var boundary = new RepositoryEditBoundary.Resolution(
            new[]
            {
                new SdkDeclarationScope(c1.Path, c1.Name, c1.Line, 15),
                new SdkDeclarationScope(c2.Path, c2.Name, c2.Line, 25)
            },
            "single-choice",
            null);

        var required = RepositoryProtection.Required(new[] { c1, c2, helper }, Array.Empty<RepositoryCallGraph.Edge>(), boundary);

        Assert.Equal(new[] { c1, c2, helper }, required);
    }

    [Fact]
    public void Required_UniqueMode_StillProtectsTargetWhenCalledAsDependency()
    {
        var selected = new Site("pkg/a.py", 10, "parse");
        var caller = new Site("pkg/b.py", 20, "load");

        var boundary = new RepositoryEditBoundary.Resolution(
            new[] { new SdkDeclarationScope(selected.Path, selected.Name, selected.Line, 20) },
            "unique",
            selected.Name);

        var direct = new[] { new RepositoryCallGraph.Edge(caller, selected) };
        var required = RepositoryProtection.Required(new[] { selected, caller }, direct, boundary);

        Assert.Equal(new[] { selected, caller }, required);
    }

    [Fact]
    public void Required_And_Verify_DetectCoordinateDrift()
    {
        var target = new Site("pkg/a.py", 10, "encode");
        var driftedBoundary = new RepositoryEditBoundary.Resolution(
            new[] { new SdkDeclarationScope(target.Path, target.Name, target.Line + 1, 25) },
            "unique",
            target.Name);

        var required = RepositoryProtection.Required(new[] { target }, Array.Empty<RepositoryCallGraph.Edge>(), driftedBoundary);
        Assert.Contains(target, required);

        var driftedPlan = new SdkPatchValidationPlan("repo", "deadbeef", new[] { target.Path }, Array.Empty<SdkRepositoryCheck>())
        {
            NonTargetChecks = new[]
            {
                new SdkRepositoryCheck("drifted", "test", Array.Empty<string>())
                {
                    Protects = target with { Line = target.Line + 1 }
                },
                new SdkRepositoryCheck("null_protect", "test", Array.Empty<string>())
                {
                    Protects = null
                }
            }
        };

        var ex = Assert.Throws<InvalidDataException>(() => RepositoryProtection.Verify(driftedPlan, required));
        Assert.Contains("pkg/a.py@10 encode", ex.Message);
    }

    [Theory]
    [InlineData("When limit is below zero, raise ValueError.", "When limit is negative, raise ValueError.")]
    [InlineData("If count is LESS THAN ZERO, fail.", "If count is negative, fail.")]
    [InlineData("For zero-length arrays, return None.", "For empty arrays, return None.")]
    [InlineData("For zero length arrays, return None.", "For empty arrays, return None.")]
    [InlineData("When input is of length zero, return 0.", "When input is empty, return 0.")]
    public void NormalizeCondition_MapsExpectedAliases(string input, string expected)
    {
        Assert.Equal(expected, RepositoryInvariant.NormalizeCondition(input));
    }

    [Fact]
    public void Bind_PositiveAliases_MatchRangeAndIndexingRisks()
    {
        var negative = new RepositoryInvariant("negative", "raise ValueError");
        var rangeSource = new[]
        {
            "def span(start, limit):",
            "    return list(range(start, limit, 2))"
        };
        Assert.NotNull(negative.Bind("When limit is less than zero, raise ValueError.", rangeSource));
        Assert.NotNull(negative.Bind("When limit is below zero, raise ValueError.", rangeSource));

        var empty = new RepositoryInvariant("empty", "return None");
        var indexSource = new[]
        {
            "def first_item(items):",
            "    return items[0]"
        };
        Assert.NotNull(empty.Bind("If items is zero-length, return None.", indexSource));
        Assert.NotNull(empty.Bind("If items is of length zero, return None.", indexSource));
    }

    [Theory]
    [InlineData("negative", "raise ValueError", "When limit is not below zero, raise ValueError.")]
    [InlineData("negative", "raise ValueError", "Values below zero are allowed; raise ValueError for strings.")]
    [InlineData("negative", "raise ValueError", "When limit is below zero, never raise ValueError.")]
    [InlineData("negative", "raise ValueError", "When limit is below zero, raise TypeError.")]
    [InlineData("negative", "raise ValueError", "When limit is below zero, warn. Otherwise raise ValueError.")]
    [InlineData("empty", "return None", "Allow zero-length items and return None on failure.")]
    [InlineData("empty", "return None", "If items is not of length zero, return None.")]
    public void Bind_NegativeAliases_ReturnNull(string kind, string effect, string problem)
    {
        var invariant = new RepositoryInvariant(kind, effect);
        var source = kind == "empty"
            ? new[] { "def head(items):", "    return items[0]" }
            : new[] { "def span(start, limit):", "    return list(range(start, limit))" };

        Assert.Null(invariant.Bind(problem, source));
    }

    [Fact]
    public void Bind_SiblingClauseNonNegative_MustNotVetoBelowZeroContract()
    {
        var invariant = new RepositoryInvariant("negative", "raise ValueError");
        var source = new[]
        {
            "def span(start, limit):",
            "    return list(range(start, limit))"
        };

        var advice = invariant.Bind("Values below zero must raise ValueError; non-negative values pass through.", source);
        Assert.NotNull(advice);
    }

    [Fact]
    public void Bind_SiblingClauseNonEmpty_MustNotVetoZeroLengthContract()
    {
        var invariant = new RepositoryInvariant("empty", "return None");
        var source = new[]
        {
            "def head(items):",
            "    return items[0]"
        };

        var advice = invariant.Bind("Zero-length input must return None; non-empty input keeps its value.", source);
        Assert.NotNull(advice);
    }
}
