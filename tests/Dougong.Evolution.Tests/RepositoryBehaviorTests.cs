namespace Dougong.Evolution.Tests;

public class RepositoryBehaviorTests
{
    private static readonly RepositoryTestObservation Control = new("control", "passed", true);
    private static readonly RepositoryTestObservation Failure = new("bug", "failed", true);
    private static readonly RepositoryTestObservation Fixed = Failure with { Outcome = "passed" };

    [Fact]
    public void PreservationAloneDoesNotTeachARepair()
    {
        RepositoryTestObservation[] baseline = [Control, Failure];
        var unchanged = RepositoryBehavior.Compare([baseline, baseline, baseline, baseline]);
        Assert.True(unchanged.Preserved);
        Assert.Empty(unchanged.Recovered);
        var result = RepositoryBehavior.Compare([baseline, baseline, [Fixed, Control], [Control, Fixed]]);
        Assert.True(result.Preserved);
        Assert.Equal(["bug"], result.Recovered);
    }

    [Fact]
    public void RejectsFlakesMissingTestsAndLostCoverage()
    {
        RepositoryTestObservation[] baseline = [Control, Failure];
        RepositoryTestObservation[] patched = [Control, Fixed];
        foreach (var bad in new RepositoryTestObservation[][] {
            [Control], [Control, Control], [Control, Failure], [Control, Fixed with { Covered = false }],
            [Control, Fixed with { Outcome = "skipped" }], [Control with { Outcome = "failed" }, Fixed] })
            Assert.False(RepositoryBehavior.Compare([baseline, baseline, patched, bad]).Preserved);
        Assert.False(RepositoryBehavior.Compare([baseline, patched, patched, patched]).Preserved);
        Assert.False(RepositoryBehavior.Compare([baseline, baseline, [Control], [Control]]).Preserved);
        Assert.False(RepositoryBehavior.Compare([[Failure], [Failure], [Fixed], [Fixed]]).Preserved);
    }

    [Fact]
    public void RequiresBreakEvenEvenWithoutBestFamily()
    {
        RepositoryDispatchPair a = new("A", 100, 80, true, true);
        var b = a with { Family = "B", AlternativeTokens = 1 };
        Assert.False(RepositoryBehavior.PreferAlternative("new", [a,b], 60, 3));
        Assert.True(RepositoryBehavior.PreferAlternative("new", [a,b], 59, 3));
        Assert.False(RepositoryBehavior.PreferAlternative("a", [a,b], 0, 3));
        foreach (var bad in new[] { a, b with { AlternativePreserved = false },
            b with { DirectTokens = 0 }, b with { AlternativeTokens = 102 } })
            Assert.False(RepositoryBehavior.PreferAlternative("new", [a,bad], 0, 3));
    }
}
