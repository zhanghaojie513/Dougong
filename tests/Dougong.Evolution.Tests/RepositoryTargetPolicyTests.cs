using Dougong.Evolution;
using Xunit;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryTargetPolicyTests
{
    [Fact]
    public void TrySelect_EmptyCandidates_Refuses()
    {
        var decision = RepositoryTargetPolicy.TrySelect([], "fix chunking");

        Assert.Null(decision.Site);
        Assert.Equal("no-candidates", decision.Reason);
    }

    [Fact]
    public void TrySelect_EmptyIssue_Refuses()
    {
        var sites = new[] { new Site("src/chunk.py", 10, "chunk_even") };

        var decision = RepositoryTargetPolicy.TrySelect(sites, "   ");

        Assert.Null(decision.Site);
        Assert.Equal("empty-issue", decision.Reason);
    }

    [Fact]
    public void TrySelect_SingleCandidate_AllowsNaturalLanguage()
    {
        var only = new Site("src/partition.py", 42, "chunk_even");

        var decision = RepositoryTargetPolicy.TrySelect([only], "最后一组元素数量不均匀，应该尽量平均分配");

        Assert.Equal(only, decision.Site);
        Assert.Equal("single-candidate", decision.Reason);
    }

    [Fact]
    public void TrySelect_DuplicateIdenticalSites_CollapsesToSingleCandidate()
    {
        var site = new Site("src/partition.py", 42, "chunk_even");

        var decision = RepositoryTargetPolicy.TrySelect([site, site], "natural language bug report");

        Assert.Equal(site, decision.Site);
        Assert.Equal("single-candidate", decision.Reason);
    }

    [Fact]
    public void TrySelect_ExactNameMatch_SelectsUniqueCandidate()
    {
        var target = new Site("src/seq.py", 12, "swap_items");
        var other = new Site("src/seq.py", 50, "reverse_items");

        var decision = RepositoryTargetPolicy.TrySelect([other, target], "Fix swap_items when indices match");

        Assert.Equal(target, decision.Site);
        Assert.Equal("exact-name", decision.Reason);
    }

    [Fact]
    public void TrySelect_SameNameMultipleLocations_RefusesAsAmbiguous()
    {
        var first = new Site("src/alpha/helper.py", 10, "normalize");
        var second = new Site("src/beta/helper.py", 20, "normalize");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Fix normalize for empty input");

        Assert.Null(decision.Site);
        Assert.Equal("ambiguous-same-name", decision.Reason);
        Assert.Throws<InvalidDataException>(() => RepositoryTargetPolicy.Select([first, second], "Fix normalize for empty input"));
    }

    [Fact]
    public void TrySelect_SameNameDisambiguatedByExactPath_SelectsMatchingSite()
    {
        var first = new Site("src/alpha/helper.py", 10, "normalize");
        var second = new Site("src/beta/helper.py", 20, "normalize");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Fix normalize in src/beta/helper.py");

        Assert.Equal(second, decision.Site);
        Assert.Equal("exact-name-disambiguated-by-path", decision.Reason);
    }

    [Fact]
    public void TrySelect_SameNameDisambiguatedByPathTokens_SelectsMatchingSite()
    {
        var first = new Site("src/alpha/utils.py", 10, "normalize");
        var second = new Site("src/beta/utils.py", 20, "normalize");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Fix normalize in beta module");

        Assert.Equal(second, decision.Site);
        Assert.Equal("exact-name-disambiguated-by-path-tokens", decision.Reason);
    }

    [Fact]
    public void TrySelect_ExactPathWithoutName_SelectsUniqueSite()
    {
        var first = new Site("src/alpha/sort.py", 10, "stable_order");
        var second = new Site("src/beta/group.py", 20, "make_batches");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Bug occurs inside src/beta/group.py");

        Assert.Equal(second, decision.Site);
        Assert.Equal("exact-path", decision.Reason);
    }

    [Fact]
    public void TrySelect_MultipleExactNames_RefusesAsAmbiguous()
    {
        var first = new Site("src/a.py", 10, "alpha_run");
        var second = new Site("src/b.py", 20, "beta_run");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Compare alpha_run and beta_run");

        Assert.Null(decision.Site);
        Assert.Equal("ambiguous-exact-names", decision.Reason);
    }

    [Fact]
    public void TrySelect_EqualHits_EarlierMentionWinsByOrder()
    {
        var first = new Site("src/a.py", 10, "alpha_helper");
        var second = new Site("src/b.py", 20, "beta_helper");

        var decision = RepositoryTargetPolicy.TrySelect(
            [second, first],
            "Fix alpha helper before touching beta helper");

        Assert.Equal(first, decision.Site);
        Assert.Equal("ranked-by-evidence", decision.Reason);
    }

    [Fact]
    public void TrySelect_EqualHitsAndSameMentionPosition_RefusesAsAmbiguousTie()
    {
        var first = new Site("src/a.py", 10, "chunk_even");
        var second = new Site("src/b.py", 20, "chunk_odd");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "Fix chunk boundary handling");

        Assert.Null(decision.Site);
        Assert.Equal("ambiguous-tie", decision.Reason);
    }

    [Fact]
    public void TrySelect_MultipleCandidatesNoTokenHits_Refuses()
    {
        var first = new Site("src/a.py", 10, "chunk_even");
        var second = new Site("src/b.py", 20, "swap_items");

        var decision = RepositoryTargetPolicy.TrySelect([first, second], "完全无关的自然语言描述");

        Assert.Null(decision.Site);
        Assert.Equal("no-target-evidence", decision.Reason);
    }

    [Fact]
    public void TrySelect_PrivateHelperDoesNotOutrankPublicCandidateOnWeakWordHits()
    {
        var pub = new Site("pkg/maths/prime_check.py", 9, "is_prime");
        var priv = new Site("pkg/matrix/matrix_operation.py", 165, "_check_not_integer");
        var other = new Site("pkg/maths/germain_primes.py", 14, "is_germain_prime");

        var decision = RepositoryTargetPolicy.TrySelect(
            [priv, pub, other],
            "The prime check must raise ValueError for negative integers.");

        Assert.Equal(pub, decision.Site);
        Assert.Equal("ranked-by-evidence", decision.Reason);
        Assert.False(RepositoryTargetPolicy.IsExplicitTargetReason(decision.Reason));
    }

    [Fact]
    public void TrySelect_ExplicitPrivateIdentifierStillSelectsExactName()
    {
        var pub = new Site("pkg/maths/prime_check.py", 9, "is_prime");
        var priv = new Site("pkg/matrix/matrix_operation.py", 165, "_check_not_integer");

        var decision = RepositoryTargetPolicy.TrySelect(
            [pub, priv],
            "Fix _check_not_integer for negative values.");

        Assert.Equal(priv, decision.Site);
        Assert.Equal("exact-name", decision.Reason);
        Assert.True(RepositoryTargetPolicy.IsExplicitTargetReason(decision.Reason));
    }

    [Fact]
    public void TrySelect_CompetingPublicSubjectEvidenceRefusesAsAmbiguousTie()
    {
        var nameOnly = new Site("pkg/other/helpers.py", 10, "check_integer");
        var pathAndName = new Site("pkg/maths/prime_check.py", 9, "is_prime");

        var decision = RepositoryTargetPolicy.TrySelect(
            [nameOnly, pathAndName],
            "The prime check must reject negative integers.");

        Assert.Null(decision.Site);
        Assert.Equal("ambiguous-tie", decision.Reason);
    }
}
