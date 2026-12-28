using System.Text.Json;
using Dougong.Evolution;
using Xunit;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

/// <summary>
/// Independent adversarial QA audit tests for commit 961629a.
/// Covers both sound edge cases that should pass and concrete bug repros
/// probing target policy, edit boundaries, invariant matching, and strategy binding.
/// </summary>
public sealed class RepositoryArchitectureAuditTests
{
    private const string EmptyMinusOne = "+    if not arr:\n+        return -1";
    private const string EmptyNone = "+    if not arr:\n+        return None";
    private const string EmptyRaiseValueError = "+    if not arr:\n+        raise ValueError()";
    private const string NegativeValueError = "+    if n < 0:\n+        raise ValueError('historical')";

    private static RepositoryLesson Lesson(string diff, string? scope = null) =>
        new(new string('a', 40), "prior", diff, [true, false], [true, true]) { ConventionScope = scope };

    // =========================================================================
    // Group A: Sound edge cases verifying 961629a hardening
    // =========================================================================

    [Fact]
    public void TargetPolicy_ExactPathSelectsPrivateHelperExplicitly()
    {
        var pub = new Site("pkg/maths/prime_check.py", 9, "is_prime");
        var priv = new Site("pkg/matrix/matrix_operation.py", 165, "_check_not_integer");

        var decision = RepositoryTargetPolicy.TrySelect(
            [pub, priv],
            "Fix negative handling in pkg/matrix/matrix_operation.py for matrix ops.");

        Assert.Equal(priv, decision.Site);
        Assert.Equal("exact-path", decision.Reason);
        Assert.True(RepositoryTargetPolicy.IsExplicitTargetReason(decision.Reason));
    }

    [Fact]
    public void EditBoundary_SingleChoiceProtectsAllCandidatesAndAllowsStrategyOnRankedSite()
    {
        var files = new Dictionary<string, string>
        {
            ["search.py"] = string.Join('\n',
                "def find_index(",
                "    sequence: list[int],",
                "    target: int,",
                ") -> int:",
                "    for idx, item in enumerate(sequence):",
                "        if item == target:",
                "            return idx",
                "    return None",
                "",
                "def other_helper(values):",
                "    return len(values)")
        };
        var sites = new[]
        {
            new Site("search.py", 1, "find_index"),
            new Site("search.py", 10, "other_helper")
        };

        var issue = "In find index, follow the project convention for empty input.";
        var boundary = RepositoryEditBoundary.Resolve(issue, sites, files);
        Assert.Equal("single-choice", boundary.Mode);
        Assert.Equal("find_index", boundary.SelectedName);
        Assert.Equal(2, boundary.Allowed.Length);

        var required = RepositoryProtection.Required(sites, [], boundary);
        Assert.Equal(2, required.Length);

        RepositoryLesson[] history =
        [
            new(new string('1', 40), "Prior", "+    if not a:\n+        return -1", [false, true], [true, true]) { ConventionScope = "local" },
            new(new string('2', 40), "Prior", "+    if not b:\n+        return -1", [false, true], [true, true]) { ConventionScope = "local" }
        ];
        var view = new RepositoryUpstream(sites, files, issue, history, symptomOnly: true, semantics: null, edges: [], conventionScope: "local", strategyEnabled: true);
        Assert.NotNull(view.Suggestion);
        Assert.Equal(sites[0], view.Suggestion!.Site);

        var accept = JsonSerializer.SerializeToElement(new
        {
            edits = new[] { new { op = "apply_strategy", target = view.Suggestion.Target, lines = Array.Empty<object>() } }
        });
        var compiled = view.Statements.Compile(accept);
        Assert.Single(compiled);
        RepositoryEditBoundary.ValidateEdits(compiled, boundary.Allowed);

        var matchingScopes = boundary.Allowed
            .Where(d => compiled.All(e => d.Path == e.Path && e.Start >= d.StartLine && e.End <= d.EndLine))
            .ToArray();
        Assert.Single(matchingScopes);
        Assert.Equal("find_index", matchingScopes[0].Name);
    }

    [Fact]
    public void Invariant_SplitTopLevelParametersHandlesNestedDelimiters()
    {
        const string raw = "items: dict[str, tuple[int, int]] = {(1, 2): 3}, /, *args, limit: int = 0, **kwargs";
        var parts = RepositoryInvariant.SplitTopLevelParameters(raw);
        Assert.Equal(
            ["items: dict[str, tuple[int, int]] = {(1, 2): 3}", "/", "*args", "limit: int = 0", "**kwargs"],
            parts);
    }

    [Fact]
    public void Invariant_StripCodeNoisePreservesEmptyStringAndRemovesComments()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def parse(text: str) -> int:",
            "    if text == \"\":  # text[0] would fail",
            "        return -1",
            "    return ord(text[0])");
        Assert.Null(inv.Bind("Return -1 for an empty string.", code.Split('\n')));
    }

    [Fact]
    public void Invariant_MultilineGenericSignatureExtractsAndBinds()
    {
        var inv = RepositoryInvariant.Extract(EmptyNone)!;
        var code = string.Join('\n',
            "def first_entry[T](",
            "    table: dict[str, list[T]],",
            "    key: str,",
            ") -> T | None:",
            "    return table[key]");
        Assert.NotNull(inv.Bind("Return None for an empty table.", code.Split('\n')));
    }

    [Fact]
    public void Strategy_VariadicPlusSingleKeywordNumericBindsCleanly()
    {
        var rows = new (string Path, int Line, string Text)[]
        {
            ("alloc.py", 1, "def alloc(*tags, count: int) -> list[int]:"),
            ("alloc.py", 2, "    return list(range(count))")
        };
        var bound = Assert.IsType<RepositoryStrategy>(RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Raise ValueError for negative input.",
            new("alloc.py", 1, "alloc"),
            rows));
        Assert.Equal(["if count < 0:", "    raise ValueError()"], bound.Lines);
    }

    // =========================================================================
    // Group B: Adversarial bug-exposing tests against commit 961629a
    // =========================================================================

    [Fact]
    public void Bug01_TargetPolicy_CompetingSubjectMustNotBeMaskedByWeakerMiddleCandidate()
    {
        var first = new Site("pkg/other/helpers.py", 10, "check_integer");
        var decoy = new Site("pkg/other/util.py", 20, "check_integer_helper");
        var rival = new Site("pkg/maths/prime_check.py", 9, "is_prime");
        const string issue = "The prime check must reject negative integers.";

        // Without decoy, [first, rival] refuses as ambiguous-tie.
        var withoutDecoy = RepositoryTargetPolicy.TrySelect([first, rival], issue);
        Assert.Null(withoutDecoy.Site);
        Assert.Equal("ambiguous-tie", withoutDecoy.Reason);

        // Adding a strictly weaker candidate (decoy) must NOT suppress competingSubject against rival.
        var withDecoy = RepositoryTargetPolicy.TrySelect([first, decoy, rival], issue);
        Assert.Null(withDecoy.Site);
        Assert.Equal("ambiguous-tie", withDecoy.Reason);
    }

    [Fact]
    public void Bug02_TargetPolicy_ZeroNameHitPathOnlyCandidateMustNotVetoFullPhraseTarget()
    {
        var strong = new Site("pkg/maths/prime_check.py", 9, "prime_check");
        var zeroNameHit = new Site("pkg/maths/negative_integer_check/util.py", 20, "helper");
        const string issue = "The prime check must reject negative integers.";

        var decision = RepositoryTargetPolicy.TrySelect([strong, zeroNameHit], issue);
        Assert.Equal(strong, decision.Site);
        Assert.Equal("ranked-by-evidence", decision.Reason);
    }

    [Fact]
    public void Bug02b_TargetPolicy_ExactPathFollowedBySentencePeriodStillMatches()
    {
        var pub = new Site("pkg/maths/prime_check.py", 9, "is_prime");
        var priv = new Site("pkg/matrix/matrix_operation.py", 165, "_check_not_integer");

        var decision = RepositoryTargetPolicy.TrySelect(
            [pub, priv],
            "Fix negative handling in pkg/matrix/matrix_operation.py.");

        Assert.Equal(priv, decision.Site);
        Assert.Equal("exact-path", decision.Reason);
    }

    [Fact]
    public void Bug03_EditBoundary_SingleChoiceDeduplicatesDuplicateSites()
    {
        var files = new Dictionary<string, string>
        {
            ["shapes.py"] = "def cube_volume(side):\n    return side ** 3\n\ndef sphere_volume(radius):\n    return radius ** 3"
        };
        var siteA = new Site("shapes.py", 1, "cube_volume");
        var siteB = new Site("shapes.py", 4, "sphere_volume");

        // Duplicate siteA in input must not yield duplicate Allowed scopes (which breaks RunAsync single-choice check).
        var resolved = RepositoryEditBoundary.Resolve("Fix volume for negative input.", [siteA, siteA, siteB], files);
        Assert.Equal("single-choice", resolved.Mode);
        Assert.Equal(2, resolved.Allowed.Length);
    }

    [Fact]
    public void Bug04_EditBoundary_ComputeSpanHandlesMultilineSignatureWithTrailingComment()
    {
        var py = string.Join('\n',
            "def find_index(",
            "    sequence: list[int],",
            "    target: int,",
            ") -> int:  # returns -1 if missing",
            "    return sequence[0]");

        var span = RepositoryEditBoundary.ComputeSpan(new("search.py", 1, "find_index"), py);
        Assert.Equal(new SdkDeclarationScope("search.py", "find_index", 1, 5), span);
    }

    [Fact]
    public void Bug05a_Invariant_MultilineDocstringMustNotTriggerFalsePositive()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def safe_length(items):",
            "    \"\"\"",
            "    Compute length safely.",
            "    Unlike items[0], this never raises IndexError.",
            "    \"\"\"",
            "    return len(items)");

        Assert.Null(inv.Bind("Return -1 for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug05b_Invariant_MultilineDocstringDefMustNotWipeFunctionParameters()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def read_first(items):",
            "    \"\"\"",
            "    Example:",
            "    def helper():",
            "        pass",
            "    \"\"\"",
            "    return items[0]");

        Assert.NotNull(inv.Bind("Return -1 for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug05c_Invariant_MultilineDocstringReturnMustNotFakeTopFallthrough()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def scan(items, target):",
            "    \"\"\"",
            "    Expected fallback:",
            "    return -1",
            "    \"\"\"",
            "    for idx, item in enumerate(items):",
            "        if item == target:",
            "            return idx",
            "    return None");

        Assert.NotNull(inv.Bind("Return -1 for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug06a_Invariant_UnsafeIndexingInNegatedIfConditionIsNotAGuard()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def first_truthy(items):",
            "    if not items[0]:",
            "        return -1",
            "    return items[0]");

        Assert.NotNull(inv.Bind("Return -1 for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug06b_Invariant_NoneComparisonDoesNotGuardEmptyCollection()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;
        var code = string.Join('\n',
            "def read(items):",
            "    if items == None:",
            "        return -1",
            "    return items[0]");

        Assert.NotNull(inv.Bind("Return -1 for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug06c_Invariant_OrConditionDoesNotGuardEmptyCollection()
    {
        var inv = RepositoryInvariant.Extract(EmptyNone)!;
        var code = string.Join('\n',
            "def pick(items, fallback):",
            "    if items or fallback:",
            "        return items[0]",
            "    return None");

        Assert.NotNull(inv.Bind("Return None for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug06d_Invariant_DecimalThresholdAndCompoundSumAreNotNegativeGuards()
    {
        var inv = RepositoryInvariant.Extract(NegativeValueError)!;
        var decimalCode = string.Join('\n',
            "def scale(n: float) -> float:",
            "    if n > 0.5:",
            "        return n * 2",
            "    return n * 3");
        Assert.NotNull(inv.Bind("Raise ValueError for negative number.", decimalCode.Split('\n')));

        var sumCode = string.Join('\n',
            "def combine(a: int, b: int) -> int:",
            "    if a + b < 0:",
            "        return 0",
            "    return b * 2");
        Assert.NotNull(inv.Bind("Raise ValueError for negative number.", sumCode.Split('\n')));
    }

    [Theory]
    [InlineData("def peek(stream):\n    return next(iter(stream), None)", EmptyNone, "Return None for an empty iterable.")]
    [InlineData("def smallest(values):\n    return min(values, default=-1)", EmptyMinusOne, "Return -1 for an empty list.")]
    [InlineData("def clamp(value, limit):\n    return min(value, limit)", EmptyMinusOne, "Return -1 for an empty input.")]
    [InlineData("def take(mapping, key):\n    return mapping.pop(key, None)", EmptyNone, "Return None for an empty dict.")]
    public void Bug07_Invariant_DefaultProtectedOrTwoArgCallsAreNotEmptyRisks(string code, string diff, string issue)
    {
        var inv = RepositoryInvariant.Extract(diff)!;
        Assert.Null(inv.Bind(issue, code.Split('\n')));
    }

    [Fact]
    public void Bug08_Invariant_NestedDefMustNotWipeOuterArgsOrLeakInnerArgs()
    {
        var inv = RepositoryInvariant.Extract(EmptyMinusOne)!;

        // False negative: nested def wipes outer parameters before outer loop.
        var nestedHelper = string.Join('\n',
            "def search(sequence, target):",
            "    def matches(item):",
            "        return item == target",
            "    for idx, item in enumerate(sequence):",
            "        if matches(item):",
            "            return idx",
            "    return None");
        Assert.NotNull(inv.Bind("Return -1 for an empty sequence.", nestedHelper.Split('\n')));

        // False positive: nested def leaks its parameter name to outer local variable.
        var leakedArg = string.Join('\n',
            "def outer(other):",
            "    def helper(items):",
            "        return len(items)",
            "    items = [1, 2, 3]",
            "    return items[0]");
        Assert.Null(inv.Bind("Return -1 for an empty list.", leakedArg.Split('\n')));
    }

    [Fact]
    public void Bug09_Invariant_RaiseFallthroughWithParensMatchesContractEffect()
    {
        var inv = RepositoryInvariant.Extract(EmptyRaiseValueError)!;
        var code = string.Join('\n',
            "def find_or_raise(sequence, target):",
            "    for idx, item in enumerate(sequence):",
            "        if item == target:",
            "            return idx",
            "    raise ValueError('not found')");

        Assert.Null(inv.Bind("Raise ValueError for an empty sequence.", code.Split('\n')));
    }

    [Fact]
    public void Bug10_Invariant_MultilineBraceAssertAndNegatedAssertAreDetected()
    {
        var inv = RepositoryInvariant.Extract(NegativeValueError)!;

        var braceAssert = string.Join('\n',
            "def check(number: int) -> bool:",
            "    assert number in {",
            "        0, 1, 2",
            "    } or number >= 0",
            "    return number == 2");
        Assert.NotNull(inv.Bind("Raise ValueError for negative integer.", braceAssert.Split('\n')));

        var negatedAssert = string.Join('\n',
            "def check(number: int) -> bool:",
            "    assert not (number < 0)",
            "    return number == 2");
        Assert.NotNull(inv.Bind("Raise ValueError for negative integer.", negatedAssert.Split('\n')));
    }

    [Fact]
    public void Bug11_Invariant_NestedGenericBracketsInSignature()
    {
        var inv = RepositoryInvariant.Extract(EmptyNone)!;
        var code = string.Join('\n',
            "def first[T: list[int]](values: list[T]) -> T:",
            "    return values[0]");
        Assert.NotNull(inv.Bind("Return None for an empty list.", code.Split('\n')));
    }

    [Fact]
    public void Bug12a_Strategy_NonNegativeClauseMustNotWronglyBindOppositeParameter()
    {
        var rows = new (string Path, int Line, string Text)[]
        {
            ("buf.py", 1, "def make_buf(offset: int, size: int):"),
            ("buf.py", 2, "    return range(offset, size)")
        };

        // "non-negative offset" is the opposite domain; actual negative role is "capacity" (unmatched).
        // Must abstain rather than binding `offset < 0`!
        var bound = RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Keep non-negative offset unchanged, and raise ValueError for negative capacity.",
            new("buf.py", 1, "make_buf"),
            rows);
        Assert.Null(bound);
    }

    [Fact]
    public void Bug12b_Strategy_NonNegativeGenericNounMustNotMaskUnmatchedRoleLaterInIssue()
    {
        var rows = new (string Path, int Line, string Text)[]
        {
            ("fmt.py", 1, "def make_list(label: str, count: int) -> list[str]:"),
            ("fmt.py", 2, "    return [label for _ in range(count)]")
        };

        // "non-negative inputs" must not satisfy roleMatch and hide unmatched "negative offset".
        var bound = RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Preserve non-negative inputs; raise ValueError for a negative offset.",
            new("fmt.py", 1, "make_list"),
            rows);
        Assert.Null(bound);
    }

    [Fact]
    public void Bug12c_Strategy_NonEmptyClauseMustNotCauseFalseAbstentionOnValidTarget()
    {
        var rows = new (string Path, int Line, string Text)[]
        {
            ("search.py", 1, "def find_index(sequence: list[int], target: int) -> int:"),
            ("search.py", 2, "    for idx, item in enumerate(sequence):"),
            ("search.py", 3, "        if item == target:"),
            ("search.py", 4, "            return idx"),
            ("search.py", 5, "    return None")
        };

        // "non-empty results" is opposite-domain; real clause asks for "empty list" (generic noun).
        var bound = RepositoryStrategy.Bind(
            Lesson(EmptyMinusOne),
            "Preserve non-empty results, and return -1 for an empty list.",
            new("search.py", 1, "find_index"),
            rows);
        Assert.NotNull(bound);
        Assert.Equal(["if not sequence:", "    return -1"], bound!.Lines);
    }

    [Fact]
    public void Bug13_Strategy_LooksNumericMustNotMisclassifyContainerOrStrAnnotations()
    {
        var containerRows = new (string Path, int Line, string Text)[]
        {
            ("slice.py", 1, "def take_prefix(items: list[int], count: int) -> list[int]:"),
            ("slice.py", 2, "    return [items[i] for i in range(count)]")
        };
        var boundContainer = RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Raise ValueError for negative input.",
            new("slice.py", 1, "take_prefix"),
            containerRows);
        Assert.NotNull(boundContainer);
        Assert.Equal(["if count < 0:", "    raise ValueError()"], boundContainer!.Lines);

        var strRows = new (string Path, int Line, string Text)[]
        {
            ("tag.py", 1, "def tag(label: str, count: int) -> str:"),
            ("tag.py", 2, "    return label + '!' * count")
        };
        var boundStr = RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Raise ValueError for negative input.",
            new("tag.py", 1, "tag"),
            strRows);
        Assert.NotNull(boundStr);
        Assert.Equal(["if count < 0:", "    raise ValueError()"], boundStr!.Lines);
    }

    [Fact]
    public void Bug14_Strategy_NonLeadingIsInstanceAndSingleQuoteDocstringMustAbstain()
    {
        var nonLeading = new (string Path, int Line, string Text)[]
        {
            ("prime.py", 1, "def check_prime(number: int) -> bool:"),
            ("prime.py", 2, "    limit = 2"),
            ("prime.py", 3, "    if not isinstance(number, int):"),
            ("prime.py", 4, "        raise TypeError('must be int')"),
            ("prime.py", 5, "    return number % limit != 0")
        };
        Assert.Null(RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Raise ValueError for negative integers.",
            new("prime.py", 1, "check_prime"),
            nonLeading));

        var singleQuoteDoc = new (string Path, int Line, string Text)[]
        {
            ("prime.py", 1, "def check_prime(number: int) -> bool:"),
            ("prime.py", 2, "    '''Check primality.'''"),
            ("prime.py", 3, "    assert isinstance(number, int) and number >= 0"),
            ("prime.py", 4, "    return number % 2 != 0")
        };
        Assert.Null(RepositoryStrategy.Bind(
            Lesson(NegativeValueError),
            "Raise ValueError for negative integers.",
            new("prime.py", 1, "check_prime"),
            singleQuoteDoc));
    }

    [Fact]
    public void Bug15_Strategy_QuotedForwardRefTypeAnnotationShouldBind()
    {
        var rows = new (string Path, int Line, string Text)[]
        {
            ("read.py", 1, "def read(items: \"list[int]\") -> int:"),
            ("read.py", 2, "    return items[0]")
        };
        var bound = RepositoryStrategy.Bind(
            Lesson(EmptyMinusOne),
            "Return -1 for an empty list.",
            new("read.py", 1, "read"),
            rows);
        Assert.NotNull(bound);
        Assert.Equal(["if not items:", "    return -1"], bound!.Lines);
    }
}
