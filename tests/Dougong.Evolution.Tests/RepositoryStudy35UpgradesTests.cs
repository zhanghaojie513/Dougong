using Dougong.Evolution;
using Xunit;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

/// <summary>
/// Unit tests covering the three post-Study-35 architectural upgrades:
/// 1) Indentation-aware Python declaration extraction in RankSites and Strategy (class methods, nested defs, ** exponent risk, 2-word noun phrase role check).
/// 2) Bounded read-only module-level constant context in RepositoryUpstream (Python and JS, up to 2 transitive hops, never editable).
/// 3) Dominant symptom-hit fallback in RepositoryTargetPolicy ("ranked-by-symptoms") + recursive/recursion family in RepositorySymptoms, preserving single-choice edit boundaries.
/// </summary>
public sealed class RepositoryStudy35UpgradesTests
{
    private const string NegativeValueError = "+    if n < 0:\n+        raise ValueError('historical')";
    private const string EmptyListReturn = "+    if not arr:\n+        return []";

    private static RepositoryLesson Lesson(string commit, string summary, string diff) =>
        new(commit, summary, diff, [false, true], [true, true]);

    private static RepositorySemanticIndex IndexFor(string issue, params (string Summary, float[] Vector)[] lessons)
    {
        var vectors = new Dictionary<string, float[]>
        {
            [RepositorySemanticIndex.Key(issue)] = [1f, 0f, 0f]
        };
        foreach (var (summary, vec) in lessons)
            vectors[RepositorySemanticIndex.Key(summary)] = vec;
        return new("test-embed", vectors);
    }

    // =========================================================================
    // Upgrade 1: RankSites indentation-aware Python body & ** risk & Strategy
    // =========================================================================

    [Fact]
    public void RankSites_PythonClassBodyIncludesInitMethodsAndMatchesPowerRisk()
    {
        var issue = "Fixed-width bit container must raise ValueError for a negative length.";
        var target = new Site("pkg/mathutils.py", 1, "Bits");
        var rows = new (string Path, int Line, string Text)[]
        {
            ("pkg/mathutils.py", 1, "class Bits:"),
            ("pkg/mathutils.py", 2, "    def __init__(self, val=0, len_=None):"),
            ("pkg/mathutils.py", 3, "        if val >= 2 ** len_:"),
            ("pkg/mathutils.py", 4, "            raise ValueError('overflow')"),
            ("pkg/mathutils.py", 5, "        self.len = len_"),
            ("pkg/mathutils.py", 6, "def unrelated(x):"),
            ("pkg/mathutils.py", 7, "    return x * 2"),
        };
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var sem = IndexFor(issue,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        var matches = sem.RankSites(issue, history, [target], rows, target);

        Assert.Single(matches);
        Assert.Equal(lesson.Commit, matches[0].Commit);
        Assert.Equal(target, matches[0].Site);
    }

    [Fact]
    public void RankSites_PythonFunctionWithNestedHelperDoesNotTruncateOuterBody()
    {
        var issue = "Set partitions must raise ValueError for a negative count.";
        var target = new Site("pkg/more.py", 1, "set_partitions");
        var rows = new (string Path, int Line, string Text)[]
        {
            ("pkg/more.py", 1, "def set_partitions(iterable, k=None):"),
            ("pkg/more.py", 2, "    items = tuple(iterable)"),
            ("pkg/more.py", 3, "    def helper(x):"),
            ("pkg/more.py", 4, "        return x"),
            ("pkg/more.py", 5, "    return list(range(k))"),
            ("pkg/more.py", 6, "def sibling(m):"),
            ("pkg/more.py", 7, "    return m * 2"),
        };
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var sem = IndexFor(issue,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        var matches = sem.RankSites(issue, history, [target], rows, target);

        Assert.Single(matches);
        Assert.Equal(lesson.Commit, matches[0].Commit);
    }

    [Fact]
    public void RankSites_PythonStillStopsAtTopLevelSiblingDeclaration()
    {
        var issue = "Helper must raise ValueError for a negative count.";
        var target = new Site("pkg/mod.py", 1, "helper");
        var rows = new (string Path, int Line, string Text)[]
        {
            ("pkg/mod.py", 1, "def helper(n):"),
            ("pkg/mod.py", 2, "    if n < 0:"),
            ("pkg/mod.py", 3, "        raise ValueError()"),
            ("pkg/mod.py", 4, "    return n"),
            ("pkg/mod.py", 5, "def sibling(n):"),
            ("pkg/mod.py", 6, "    return list(range(n))"),
        };
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var sem = IndexFor(issue,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        var matches = sem.RankSites(issue, history, [target], rows, target);

        // helper already guards n < 0; sibling's range(n) must NOT leak into helper's body.
        Assert.Empty(matches);
    }

    [Fact]
    public void Strategy_AllowsNestedHelperAndTwoWordRolePhraseWhileVetoingUnmatchedRole()
    {
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var site = new Site("pkg/stats.py", 1, "moving_sum");
        var rows = new (string Path, int Line, string Text)[]
        {
            ("pkg/stats.py", 1, "def moving_sum(items: list[int], size: int) -> list[int]:"),
            ("pkg/stats.py", 2, "    total = 0"),
            ("pkg/stats.py", 3, "    def step(v):"),
            ("pkg/stats.py", 4, "        return v"),
            ("pkg/stats.py", 5, "    return [total for _ in range(size)]"),
        };

        // Two-word noun phrase "negative window size" matches parameter `size` via head noun.
        var matched = RepositoryStrategy.Bind(
            lesson,
            "Moving sum must raise ValueError for a negative window size.",
            site,
            rows);
        Assert.NotNull(matched);
        Assert.Equal(["if size < 0:", "    raise ValueError()"], matched!.Lines);
        Assert.Equal(2, matched.Anchor);

        // Unmatched role "negative divisor value" on (a, b, n) still vetoes.
        var divisorSite = new Site("pkg/math.py", 1, "mod_div");
        var divisorRows = new (string Path, int Line, string Text)[]
        {
            ("pkg/math.py", 1, "def mod_div(a: int, b: int, n: int) -> int:"),
            ("pkg/math.py", 2, "    return (a + b) % n"),
        };
        var vetoed = RepositoryStrategy.Bind(
            lesson,
            "Modular division must raise ValueError for a negative divisor value.",
            divisorSite,
            divisorRows);
        Assert.Null(vetoed);
    }

    [Fact]
    public void Strategy_RefusesEntryInsertionWhenFirstExecutableLineIsNestedDef()
    {
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var site = new Site("pkg/nested.py", 1, "compute");
        var rows = new (string Path, int Line, string Text)[]
        {
            ("pkg/nested.py", 1, "def compute(n: int) -> list[int]:"),
            ("pkg/nested.py", 2, "    def inner(x):"),
            ("pkg/nested.py", 3, "        return x"),
            ("pkg/nested.py", 4, "    return list(range(n))"),
        };

        Assert.Null(RepositoryStrategy.Bind(lesson, "Compute must raise ValueError for a negative n.", site, rows));
    }

    // =========================================================================
    // Upgrade 2: Bounded Read-Only Module Constants Context
    // =========================================================================

    [Fact]
    public void Upstream_IncludesTransitiveReadOnlyPythonModuleConstantsWithoutMakingThemEditable()
    {
        var code = string.Join('\n',
            "UNRELATED_CONST = 999",
            "__all__ = ['bytes2human']",
            "_SIZE_SYMBOLS = ('B', 'K', 'M', 'Y')",
            "_SIZE_BOUNDS = [(1024 ** i, s) for i, s in enumerate(_SIZE_SYMBOLS)]",
            "_SIZE_RANGES = list(zip(_SIZE_BOUNDS, _SIZE_BOUNDS[1:]))",
            "",
            "def bytes2human(nbytes):",
            "    for (size, sym), (next_size, _) in _SIZE_RANGES:",
            "        if nbytes < next_size:",
            "            return f'{nbytes // size}{sym}'",
            "    return f'{nbytes}B'");

        var site = new Site("pkg/strutils.py", 7, "bytes2human");
        var upstream = new RepositoryUpstream(
            [site],
            new Dictionary<string, string> { ["pkg/strutils.py"] = code },
            "Human readable bytes should use yottabyte suffix.",
            [],
            symptomOnly: true);

        Assert.Contains("Read-only module constants:", upstream.LinePrompt);
        Assert.Contains("_SIZE_SYMBOLS = ('B', 'K', 'M', 'Y')", upstream.LinePrompt);
        Assert.Contains("_SIZE_BOUNDS =", upstream.LinePrompt);
        Assert.Contains("_SIZE_RANGES =", upstream.LinePrompt);
        Assert.DoesNotContain("UNRELATED_CONST", upstream.LinePrompt);
        Assert.DoesNotContain("__all__", upstream.LinePrompt);

        // Module constant lines (1..5) must NOT be in Shown (editable scope).
        Assert.DoesNotContain(3, upstream.Shown["pkg/strutils.py"]);
        Assert.DoesNotContain(4, upstream.Shown["pkg/strutils.py"]);
        Assert.DoesNotContain(5, upstream.Shown["pkg/strutils.py"]);
        Assert.Contains(7, upstream.Shown["pkg/strutils.py"]);
    }

    [Fact]
    public void Upstream_ReadOnlyConstantsSkipUnclosedHugeTablesAndJsArrowFunctions()
    {
        var pyCode = string.Join('\n',
            "HUGE_MAP = {",
            "    'a': 1,",
            "    'b': 2,",
            "    'c': 3,",
            "    'd': 4,",
            "    'e': 5,",
            "    'f': 6,",
            "    'g': 7,",
            "    'h': 8,",
            "}",
            "SMALL_OFFSET = 2",
            "def f(k):",
            "    return HUGE_MAP.get(k, 0) + SMALL_OFFSET");

        var pySite = new Site("pkg/m.py", 12, "f");
        var pyUpstream = new RepositoryUpstream(
            [pySite],
            new Dictionary<string, string> { ["pkg/m.py"] = pyCode },
            "Fix lookup.",
            [],
            symptomOnly: true);

        Assert.Contains("SMALL_OFFSET = 2", pyUpstream.LinePrompt);
        Assert.DoesNotContain("HUGE_MAP =", pyUpstream.LinePrompt);

        var jsCode = string.Join('\n',
            "export const UNITS = ['B', 'K', 'M'];",
            "export const helperFn = (x) => x + 1;",
            "export function formatBytes(n) {",
            "  return helperFn(n) + UNITS[0];",
            "}");

        var jsSite = new Site("pkg/m.js", 3, "formatBytes");
        var jsUpstream = new RepositoryUpstream(
            [jsSite],
            new Dictionary<string, string> { ["pkg/m.js"] = jsCode },
            "Fix formatting.",
            [],
            symptomOnly: true);

        Assert.Contains("Read-only module constants:", jsUpstream.LinePrompt);
        Assert.Contains("export const UNITS = ['B', 'K', 'M'];", jsUpstream.LinePrompt);
        Assert.DoesNotContain("Read-only module constants:\nexport const helperFn", jsUpstream.LinePrompt);
    }

    // =========================================================================
    // Upgrade 3: Dominant Symptom Fallback & Recursive Morphology Family
    // =========================================================================

    [Fact]
    public void TargetPolicy_SymptomFallbackSelectsDominantPublicHitAndKeepsSingleChoiceBoundary()
    {
        var unzip = new Site("toolz/sandbox/core.py", 98, "unzip");
        var partition = new Site("toolz/itertoolz.py", 628, "partition");
        var hits = new RepositorySymptoms.Hit[]
        {
            new(unzip, 0, 24.0, 4.0, 0, 4),
            new(partition, 0, 12.0, 0, 0, 2),
        };
        var issue = "Inverse zipping of a sequence into column iterators must return [] for an empty sequence.";

        // Without symptom hits: no lexical name/path hits -> abstains.
        var lexicalOnly = RepositoryTargetPolicy.TrySelect([unzip, partition], issue);
        Assert.Null(lexicalOnly.Site);
        Assert.Equal("no-target-evidence", lexicalOnly.Reason);

        // With dominant symptom hits (>= 1.5x margin, coverage >= 2): selects unzip as retrieval target.
        var withSymptoms = RepositoryTargetPolicy.TrySelect([unzip, partition], issue, hits);
        Assert.Equal(unzip, withSymptoms.Site);
        Assert.Equal("ranked-by-symptoms", withSymptoms.Reason);

        // ranked-by-symptoms is NOT explicit -> edit boundary remains single-choice!
        Assert.False(RepositoryTargetPolicy.IsExplicitTargetReason(withSymptoms.Reason));
        var files = new Dictionary<string, string>
        {
            ["toolz/sandbox/core.py"] = string.Join('\n', Enumerable.Repeat("", 97).Concat(["def unzip(seq):", "    return list(seq)"])),
            ["toolz/itertoolz.py"] = string.Join('\n', Enumerable.Repeat("", 627).Concat(["def partition(n, seq):", "    return list(seq)"])),
        };
        var boundary = RepositoryEditBoundary.Resolve(issue, [unzip, partition], files);
        Assert.Equal("single-choice", boundary.Mode);
        Assert.Equal(2, boundary.Allowed.Length);
    }

    [Fact]
    public void TargetPolicy_SymptomFallbackRefusesCloseMarginOrLowCoverageAndNeverOverridesAmbiguity()
    {
        var a = new Site("pkg/a.py", 1, "alpha");
        var b = new Site("pkg/b.py", 1, "beta");
        var issue = "Inverse column splitting must return [] for empty sequence.";

        // Close margin (20 vs 15 => 1.33x < 1.5x) must refuse.
        var closeHits = new RepositorySymptoms.Hit[]
        {
            new(a, 0, 20.0, 0, 0, 3),
            new(b, 0, 15.0, 0, 0, 2),
        };
        var closeDecision = RepositoryTargetPolicy.TrySelect([a, b], issue, closeHits);
        Assert.Null(closeDecision.Site);
        Assert.Equal("no-target-evidence", closeDecision.Reason);

        // Coverage < 2 must refuse even with dominant score.
        var lowCoverage = new RepositorySymptoms.Hit[]
        {
            new(a, 0, 40.0, 0, 0, 1),
        };
        var lowDecision = RepositoryTargetPolicy.TrySelect([a, b], issue, lowCoverage);
        Assert.Null(lowDecision.Site);
        Assert.Equal("no-target-evidence", lowDecision.Reason);

        // Must never override an existing lexical ambiguous-tie!
        var dup1 = new Site("pkg/one.py", 1, "compute");
        var dup2 = new Site("pkg/two.py", 1, "compute");
        var dominantHit = new RepositorySymptoms.Hit[]
        {
            new(dup1, 50.0, 20.0, 0, 0, 4),
            new(dup2, 5.0, 0, 0, 0, 1),
        };
        var ambig = RepositoryTargetPolicy.TrySelect([dup1, dup2], "Fix compute behavior.", dominantHit);
        Assert.Null(ambig.Site);
        Assert.Equal("ambiguous-same-name", ambig.Reason);
    }

    [Fact]
    public void TargetPolicy_SymptomFallbackPrefersPublicOverPrivateHelper()
    {
        var priv = new Site("pkg/m.py", 1, "_helper_a");
        var pub = new Site("pkg/m.py", 10, "unzip");
        var hits = new RepositorySymptoms.Hit[]
        {
            new(priv, 0, 30.0, 0, 0, 3),
            new(pub, 0, 25.0, 0, 0, 3),
        };

        var decision = RepositoryTargetPolicy.TrySelect(
            [priv, pub],
            "Inverse column splitting must return [] for empty sequence.",
            hits);
        Assert.Equal(pub, decision.Site);
        Assert.Equal("ranked-by-symptoms", decision.Reason);
    }

    [Fact]
    public void Symptoms_RecursiveMatchesRecursionInFunctionName()
    {
        var index = string.Join('\n',
            "abc:maths/sum_of_digits.py:1:def sum_of_digits(n: int) -> int:",
            "abc:maths/sum_of_digits.py:2:    \"\"\"Find the sum of digits of a number.\"\"\"",
            "abc:maths/sum_of_digits.py:3:    return n",
            "abc:maths/sum_of_digits.py:5:def sum_of_digits_recursion(n: int) -> int:",
            "abc:maths/sum_of_digits.py:6:    \"\"\"Find the sum of digits of a number using recursion.\"\"\"",
            "abc:maths/sum_of_digits.py:7:    return n if n < 10 else n % 10 + sum_of_digits(n // 10)");

        var sites = RepositorySymptoms.Locate(
            index,
            "Recursive sum of digits for an integer should recurse directly instead of delegating to the iterative helper.",
            out _,
            out _,
            out var ranked);

        Assert.Equal("sum_of_digits_recursion", ranked[0].Site.Name);
        Assert.Contains(sites, s => s.Name == "sum_of_digits_recursion");
    }

    [Fact]
    public void Upstream_EndToEndSymptomFallbackEnablesRetrievalAndStrategyForSingleWordApi()
    {
        var issue = "Inverse column splitting into iterators must return [] for an empty sequence.";
        var unzip = new Site("toolz/sandbox/core.py", 1, "unzip");
        var partition = new Site("toolz/itertoolz.py", 1, "partition");
        var files = new Dictionary<string, string>
        {
            ["toolz/sandbox/core.py"] = "def unzip(seq):\n    seq = iter(seq)\n    first = tuple(next(seq))\n    return first",
            ["toolz/itertoolz.py"] = "def partition(n, seq):\n    return list(seq)",
        };
        var hits = new RepositorySymptoms.Hit[]
        {
            new(unzip, 0, 30.0, 5.0, 0, 4),
            new(partition, 0, 10.0, 0, 0, 2),
        };
        var lesson = Lesson(new string('e', 40), "Empty collection must return [] before indexing.", EmptyListReturn);
        var sem = IndexFor(issue,
            ("Empty collection must return [] before indexing.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        var upstream = new RepositoryUpstream(
            [unzip, partition],
            files,
            issue,
            history,
            symptomOnly: true,
            sem,
            [],
            conventionScope: null,
            strategyEnabled: true,
            symptomHits: hits);

        // Parameter seq is reassigned (`seq = iter(seq)`), so retrieval hits with summary advice
        // while strategy conservatively abstains (avoiding wrong return [] for an iterator-returning function).
        Assert.Equal("ranked-by-symptoms", upstream.TargetDecision?.Reason);
        Assert.Equal(unzip, upstream.TargetDecision?.Site);
        Assert.Equal([lesson.Commit], upstream.Evidence);
        Assert.Null(upstream.Suggestion);

        // When the single-word API directly indexes without reassigning `seq`, both retrieval and strategy bind!
        var filesDirect = new Dictionary<string, string>
        {
            ["toolz/sandbox/core.py"] = "def unzip(seq):\n    first = seq[0]\n    return [first]",
            ["toolz/itertoolz.py"] = "def partition(n, seq):\n    return list(seq)",
        };
        var upstreamDirect = new RepositoryUpstream(
            [unzip, partition],
            filesDirect,
            issue,
            history,
            symptomOnly: true,
            sem,
            [],
            conventionScope: null,
            strategyEnabled: true,
            symptomHits: hits);

        Assert.Equal("ranked-by-symptoms", upstreamDirect.TargetDecision?.Reason);
        Assert.Equal([lesson.Commit], upstreamDirect.Evidence);
        Assert.NotNull(upstreamDirect.Suggestion);
    }

    // =========================================================================
    // Independent Blind Adversarial Audit Regressions (All 16 Findings)
    // =========================================================================

    [Fact]
    public void NestedDef_DoesNotLeakInnerRiskOrReassignmentIntoOuterFunction()
    {
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var issue = "Outer must raise ValueError for a negative n.";
        var sem = IndexFor(issue,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        // Finding #1A: already-guarded outer + risky nested def inner(y) must NOT trigger duplicate guard.
        var targetA = new Site("pkg/m.py", 1, "outer");
        var rowsA = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "def outer(n: int) -> list[int]:"),
            ("pkg/m.py", 2, "    if n < 0:"),
            ("pkg/m.py", 3, "        raise ValueError('already guarded')"),
            ("pkg/m.py", 4, "    def inner(y: int) -> list[int]:"),
            ("pkg/m.py", 5, "        return list(range(y))"),
            ("pkg/m.py", 6, "    return inner(5)"),
        };
        Assert.Empty(sem.RankSites(issue, history, [targetA], rowsA, targetA));
        Assert.Null(RepositoryStrategy.Bind(lesson, issue, targetA, rowsA));

        // Finding #1B: shadowed inner(n) called with abs(n) must NOT trigger outer risk.
        var rowsB = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "def outer(n: int) -> list[int]:"),
            ("pkg/m.py", 2, "    def inner(n: int) -> list[int]:"),
            ("pkg/m.py", 3, "        return list(range(n))"),
            ("pkg/m.py", 4, "    return inner(abs(n))"),
        };
        Assert.Empty(sem.RankSites(issue, history, [targetA], rowsB, targetA));
        Assert.Null(RepositoryStrategy.Bind(lesson, issue, targetA, rowsB));

        // Finding #16: reassignment inside nested def must NOT veto outer binding.
        var rowsC = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "def outer(n: int) -> list[int]:"),
            ("pkg/m.py", 2, "    total = 0"),
            ("pkg/m.py", 3, "    def inner():"),
            ("pkg/m.py", 4, "        n = 5"),
            ("pkg/m.py", 5, "        return n"),
            ("pkg/m.py", 6, "    return [total for _ in range(n)]"),
        };
        var boundC = RepositoryStrategy.Bind(lesson, issue, targetA, rowsC);
        Assert.NotNull(boundC);
        Assert.Equal(["if n < 0:", "    raise ValueError()"], boundC!.Lines);
    }

    [Fact]
    public void Strategy_StopwordRoleHeadDoesNotBypassRoleMismatchVeto()
    {
        // Finding #5: "by" and "at" in "negative offset by default" / "negative divisor at runtime"
        // must not satisfy MatchesRole against step_by / at.
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var siteA = new Site("pkg/m.py", 1, "group");
        var rowsA = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "def group(items: list[int], step_by: int):"),
            ("pkg/m.py", 2, "    return list(range(step_by))"),
        };
        Assert.Null(RepositoryStrategy.Bind(lesson, "Group must raise ValueError for a negative offset by default.", siteA, rowsA));

        var siteB = new Site("pkg/m.py", 1, "slice_at");
        var rowsB = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "def slice_at(items: list[int], at: int):"),
            ("pkg/m.py", 2, "    return list(range(at))"),
        };
        Assert.Null(RepositoryStrategy.Bind(lesson, "Slice must raise ValueError for a negative divisor at runtime.", siteB, rowsB));
    }

    [Fact]
    public void Strategy_HandlesIndentedMethodsFollowedByColZeroLinesAndTabIndentation()
    {
        // Finding #9A: col-0 line "size = 1" after indented method must NOT be swallowed.
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var siteA = new Site("pkg/m.py", 2, "method");
        var rowsA = new (string Path, int Line, string Text)[]
        {
            ("pkg/m.py", 1, "class Box:"),
            ("pkg/m.py", 2, "    def method(self, size: int) -> list[int]:"),
            ("pkg/m.py", 3, "        return list(range(size))"),
            ("pkg/m.py", 4, "size = 1"),
        };
        var boundA = RepositoryStrategy.Bind(lesson, "Method must raise ValueError for a negative size.", siteA, rowsA);
        Assert.NotNull(boundA);
        Assert.Equal(["if size < 0:", "    raise ValueError()"], boundA!.Lines);

        // Finding #9B: tab-indented Python function binds cleanly.
        var siteB = new Site("pkg/t.py", 1, "compute");
        var rowsB = new (string Path, int Line, string Text)[]
        {
            ("pkg/t.py", 1, "def compute(n: int) -> list[int]:"),
            ("pkg/t.py", 2, "\treturn list(range(n))"),
        };
        var boundB = RepositoryStrategy.Bind(lesson, "Compute must raise ValueError for a negative n.", siteB, rowsB);
        Assert.NotNull(boundB);
        Assert.Equal(["if n < 0:", "    raise ValueError()"], boundB!.Lines);
    }

    [Fact]
    public void RankSites_HandlesMultilineClassHeaderAndUnindentedSingleQuoteDocstring()
    {
        var lesson = Lesson(new string('1', 40), "Negative size must raise ValueError.", NegativeValueError);
        var issueA = "Fixed-width bit container must raise ValueError for a negative length.";
        var semA = IndexFor(issueA,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var history = new[]
        {
            lesson,
            Lesson(new string('2', 40), "Noise one.", "+    return 1"),
            Lesson(new string('3', 40), "Noise two.", "+    return 2"),
            Lesson(new string('4', 40), "Noise three.", "+    return 3"),
        };

        // Finding #10A: multiline class header.
        var targetA = new Site("pkg/bits.py", 1, "Bits");
        var rowsA = new (string Path, int Line, string Text)[]
        {
            ("pkg/bits.py", 1, "class Bits("),
            ("pkg/bits.py", 2, "    BaseA,"),
            ("pkg/bits.py", 3, "    BaseB,"),
            ("pkg/bits.py", 4, "):"),
            ("pkg/bits.py", 5, "    def __init__(self, val=0, len_=None):"),
            ("pkg/bits.py", 6, "        if val >= 2 ** len_:"),
            ("pkg/bits.py", 7, "            raise ValueError('overflow')"),
        };
        Assert.Single(semA.RankSites(issueA, history, [targetA], rowsA, targetA));

        // Finding #10B: unindented '''...''' docstring inside def.
        var issueB = "Compute must raise ValueError for a negative n.";
        var semB = IndexFor(issueB,
            ("Negative size must raise ValueError.", [0.95f, 0.05f, 0f]),
            ("Noise one.", [0f, 1f, 0f]),
            ("Noise two.", [0f, 0f, 1f]),
            ("Noise three.", [0f, 0.7f, 0.7f]));
        var targetB = new Site("pkg/doc.py", 1, "compute");
        var rowsB = new (string Path, int Line, string Text)[]
        {
            ("pkg/doc.py", 1, "def compute(n):"),
            ("pkg/doc.py", 2, "    '''"),
            ("pkg/doc.py", 3, "Unindented docstring line"),
            ("pkg/doc.py", 4, "    '''"),
            ("pkg/doc.py", 5, "    return list(range(n))"),
        };
        Assert.Single(semB.RankSites(issueB, history, [targetB], rowsB, targetB));
        Assert.NotNull(RepositoryStrategy.Bind(lesson, issueB, targetB, rowsB));
    }

    [Fact]
    public void Upstream_ReadOnlyConstantsHandleTripleQuotesMutationsKeywordsMultilineCallsAndNoise()
    {
        // Findings #2, #6, #11, #12, #14 (Python)
        var pyCode = string.Join('\n',
            "TEMPLATE = \"\"\"",
            "FAKE_CONST = 999",
            "\"\"\"",
            "REAL_CONST = 42",
            "LIMIT = 10",
            "LIMIT = 20",
            "MUTATED_LIST = [1, 2]",
            "MUTATED_LIST.append(3)",
            "CONFIG = dict(",
            "foo=1,",
            "bar=2,",
            ")",
            "SECRET = 123",
            "if False: MODE = 1",
            "else: MODE = 2",
            "def f(x):",
            "    if x > 0: return REAL_CONST + LIMIT + MUTATED_LIST[0] + CONFIG['foo'] + foo",
            "    else: return 'SECRET'  # SECRET FAKE_CONST");

        var site = new Site("pkg/m.py", 16, "f");
        var upstream = new RepositoryUpstream(
            [site],
            new Dictionary<string, string> { ["pkg/m.py"] = pyCode },
            "Fix f.",
            [],
            symptomOnly: true);

        Assert.Contains("REAL_CONST = 42", upstream.LinePrompt);
        Assert.Contains("CONFIG = dict(", upstream.LinePrompt);
        Assert.DoesNotContain("FAKE_CONST = 999", upstream.LinePrompt);
        Assert.DoesNotContain("LIMIT = 10", upstream.LinePrompt);
        Assert.DoesNotContain("MUTATED_LIST = [1, 2]", upstream.LinePrompt);
        Assert.DoesNotContain("SECRET = 123", upstream.LinePrompt);
        Assert.DoesNotContain("else: MODE = 2", upstream.LinePrompt);
        // Ensure `foo=1,` was not duplicated as a standalone constant block after CONFIG.
        var constSection = upstream.LinePrompt.Split("Read-only module constants:\n")[1];
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(constSection, @"\bfoo=1,"));
    }

    [Fact]
    public void Upstream_ReadOnlyConstantsHandleJsBlockCommentsTemplatesMultilineArrowsAndDollarIds()
    {
        // Findings #7A, #7B, #7C, #13 (JS)
        var jsCode = string.Join('\n',
            "/*",
            "export const FAKE = 1;",
            "*/",
            "export const LINKS = [`https://a.com/(1)`, `https://b.com`];",
            "export const $UNITS = ['B', 'K'];",
            "export const arrowFn = (",
            "  x",
            ") => x + 1;",
            "export function run(n) {",
            "  return FAKE + LINKS.length + $UNITS.length + arrowFn(n);",
            "}");

        var site = new Site("pkg/m.js", 9, "run");
        var upstream = new RepositoryUpstream(
            [site],
            new Dictionary<string, string> { ["pkg/m.js"] = jsCode },
            "Fix run.",
            [],
            symptomOnly: true);

        Assert.Contains("Read-only module constants:", upstream.LinePrompt);
        Assert.Contains("export const LINKS =", upstream.LinePrompt);
        Assert.Contains("export const $UNITS = ['B', 'K'];", upstream.LinePrompt);
        Assert.DoesNotContain("export const FAKE = 1;", upstream.LinePrompt);
        Assert.DoesNotContain("export const arrowFn", upstream.LinePrompt);
    }

    [Fact]
    public void Symptoms_SuffixAnchorDoesNotBiasThreeWordSiblingsOrSuppressBaseOnPartialOverlapOrFalseMatchIveIon()
    {
        // Finding #3: binary_search vs binary_search_list must NOT give +100 anchor to binary_search_list.
        var indexA = string.Join('\n',
            "abc:pkg/search.py:1:def binary_search(arr, target):",
            "abc:pkg/search.py:2:    \"\"\"Binary search on a sorted sequence returning -1 when target is missing.\"\"\"",
            "abc:pkg/search.py:3:    return -1",
            "abc:pkg/search.py:5:def binary_search_list(arr, target):",
            "abc:pkg/search.py:6:    return -1");
        RepositorySymptoms.Locate(indexA, "Binary search on a sorted list must return -1 when target is missing.",
            out _, out _, out var rankedA);
        Assert.All(rankedA, h => Assert.Equal(0, h.Anchor));
        Assert.Equal("binary_search", rankedA[0].Site.Name);

        // Finding #8: sum_of_digits vs sum_of_digits_compact_integer keeps base +100 anchor when "compact" is absent.
        var indexB = string.Join('\n',
            "abc:maths/sum_of_digits.py:1:def sum_of_digits(n):",
            "abc:maths/sum_of_digits.py:2:    return n",
            "abc:maths/sum_of_digits.py:4:def sum_of_digits_compact_integer(n):",
            "abc:maths/sum_of_digits.py:5:    return n");
        RepositorySymptoms.Locate(indexB, "Sum of digits for an integer must raise ValueError for negative input.",
            out _, out _, out var rankedB);
        var baseHit = Assert.Single(rankedB, h => h.Site.Name == "sum_of_digits");
        var compactHit = Assert.Single(rankedB, h => h.Site.Name == "sum_of_digits_compact_integer");
        Assert.Equal(100, baseHit.Anchor);
        Assert.Equal(0, compactHit.Anchor);

        // Finding #15: passive must NOT match passion via over-broad -ive/-ion stemming.
        var indexC = string.Join('\n',
            "abc:pkg/m.py:1:def passion_mode(x):",
            "abc:pkg/m.py:2:    return x",
            "abc:pkg/m.py:4:def passive_mode(x):",
            "abc:pkg/m.py:5:    return x");
        RepositorySymptoms.Locate(indexC, "Fix passive behavior.", out _, out _, out var rankedC);
        Assert.Single(rankedC);
        Assert.Equal("passive_mode", rankedC[0].Site.Name);
    }

    [Fact]
    public void TargetPolicy_SymptomFallbackSortsDeduplicatesAndRejectsNonFiniteScores()
    {
        // Findings #4A, #4B, #4C
        var a = new Site("pkg/a.py", 1, "alpha");
        var b = new Site("pkg/b.py", 1, "beta");
        var c = new Site("pkg/c.py", 1, "gamma");
        var issue = "Inverse column splitting must return [] for empty sequence.";

        // Unsorted with close top-2 (40 vs 30 => 1.33x < 1.5x) must refuse.
        var unsortedClose = new RepositorySymptoms.Hit[]
        {
            new(b, 0, 30.0, 0, 0, 3),
            new(c, 0, 10.0, 0, 0, 2),
            new(a, 0, 40.0, 0, 0, 4),
        };
        Assert.Null(RepositoryTargetPolicy.TrySelect([a, b, c], issue, unsortedClose).Site);

        // Unsorted with dominant winner (30 vs 10) selects a.
        var unsortedDominant = new RepositorySymptoms.Hit[]
        {
            new(b, 0, 10.0, 0, 0, 2),
            new(a, 0, 30.0, 0, 0, 3),
        };
        Assert.Equal(a, RepositoryTargetPolicy.TrySelect([a, b], issue, unsortedDominant).Site);

        // Duplicate Site for winner must NOT self-veto.
        var dupWinner = new RepositorySymptoms.Hit[]
        {
            new(a, 0, 30.0, 0, 0, 4),
            new(a, 0, 30.0, 0, 0, 4),
            new(b, 0, 10.0, 0, 0, 2),
        };
        Assert.Equal(a, RepositoryTargetPolicy.TrySelect([a, b], issue, dupWinner).Site);

        // Duplicate Site for winner with lower second copy must NOT hide close rival b(28).
        var dupHidingRival = new RepositorySymptoms.Hit[]
        {
            new(a, 0, 30.0, 0, 0, 4),
            new(a, 0, 10.0, 0, 0, 2),
            new(b, 0, 28.0, 0, 0, 3),
        };
        Assert.Null(RepositoryTargetPolicy.TrySelect([a, b], issue, dupHidingRival).Site);

        // Non-finite scores (+Inf / NaN) must be rejected.
        var infHits = new RepositorySymptoms.Hit[]
        {
            new(a, 0, double.PositiveInfinity, 0, 0, 4),
            new(b, 0, double.PositiveInfinity, 0, 0, 4),
        };
        Assert.Null(RepositoryTargetPolicy.TrySelect([a, b], issue, infHits).Site);
    }
}
