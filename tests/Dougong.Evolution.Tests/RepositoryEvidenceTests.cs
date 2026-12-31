namespace Dougong.Evolution.Tests;

public class RepositoryEvidenceTests
{
    private static readonly string Rule = new('a',64);
    private static RepositoryEvidence Row(string repo) => new(Rule,repo,repo,new string('b',40),
        new string('c',64),new string('d',64),"engine1","engine2",
        [new("1",false,"0","1","1","1","1"),new("2",false,"1","1","1","1","1"),
         new("3",true,"1","0","0","0","0"),new("4",true,"0","0","0","0","0")]);

    [Fact]
    public void AliasesAndMissingControlsCannotPromote()
    {
        var a = Row("a");
        var b = Row("b") with { Family = "A" };
        Assert.False(RepositoryEvidenceLedger.Replay(Rule,[a,b]).Durable);
        b.Witnesses[3] = b.Witnesses[3] with { Original = "1" };
        Assert.True(RepositoryEvidenceLedger.Replay(Rule,[a,b]).Quarantined);
        Assert.Throws<InvalidDataException>(() => RepositoryEvidenceLedger.Replay(Rule,
            [a with { SecondEngine = "ENGINE1" }]));
        Assert.Throws<InvalidDataException>(() => RepositoryEvidenceLedger.Replay(Rule,[a,a]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CounterexampleRevokesAndCannotBeForgotten(bool unstable)
    {
        var a = Row("a");
        var b = Row("b");
        var c = Row("c");
        var old = RepositoryEvidenceLedger.Replay(Rule,[a,b]);
        Assert.True(old.Durable);
        var probe = c.Witnesses[2];
        c.Witnesses[2] = unstable ? probe with { Reverse = "1" } : probe with { Second = "1" };
        var next = RepositoryEvidenceLedger.Replay(Rule,[a,b,c],old);
        Assert.True(next.Quarantined);
        Assert.False(next.Durable);
        Assert.Throws<InvalidDataException>(() => RepositoryEvidenceLedger.Replay(Rule,[a,b],next));
        Assert.Throws<InvalidDataException>(() => RepositoryEvidenceLedger.Replay(Rule,[a,b,Row("c")],next));
        Assert.True(old.Durable);
    }
}
