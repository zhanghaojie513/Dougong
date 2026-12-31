namespace Dougong.Evolution.Tests;

public class RepositoryRetentionTests
{
    private static RepositoryReplayCase Entry(string patch,long cost=8,bool control=true)=>
        new("example",new string('b',40),new string('1',64),
            new HarnessCheckSnapshot(patch,[new("bug",true,"a"),new("control",control,"b")]),cost);
    private static Task<RepositoryReplayCase> Replay(string id,RepositoryReplayCase c,CancellationToken ct)=>Task.FromResult(c);

    [Fact]
    public void DisagreementAndMissingControlsCannotSupplyACheck()
    {
        RepositoryPrediction[] votes=[new("a","0","1","1"),new("b","0","0","1"),new("c","0",null,null)];
        Assert.False(new RepositoryHypotheses(votes).Usable);
        votes[1]=votes[1] with {Tests="0"};
        var claims=new RepositoryHypotheses(votes);
        Assert.True(claims.Matches(new Dictionary<string,string>{{"a","1"},{"b","0"}}));
        Assert.False(claims.Matches(new Dictionary<string,string>{{"a","1"}}));
        Assert.Throws<InvalidDataException>(()=>new RepositoryHypotheses([votes[0],votes[0]]));
    }

    [Fact]
    public async Task LosingOneControlCannotBeOffsetByOtherTasksOrLowerCost()
    {
        var prior=new RepositoryRetention(new Dictionary<string,RepositoryReplayCase>{{"old",Entry("a")}});
        var next=await prior.AdvanceAsync(new Dictionary<string,RepositoryReplayCase>{
            {"old",Entry("b",1,false)},{"new",Entry("c")}},Replay);
        Assert.Equal("a",next.Cases["old"].Snapshot.SourceHash);
        Assert.Equal(2,next.Cases.Count);
        Assert.Single(prior.Cases);
        var cheap=await next.AdvanceAsync(new Dictionary<string,RepositoryReplayCase>{{"old",Entry("d",6)}},Replay);
        Assert.Equal("d",cheap.Cases["old"].Snapshot.SourceHash);
        Assert.Equal("a",prior.Cases["old"].Snapshot.SourceHash);
    }

    [Fact]
    public async Task DetectsStaleReplayAndPreventsTaskAliasing()
    {
        var old=new RepositoryRetention(new Dictionary<string,RepositoryReplayCase>{{"t",Entry("a")}});
        await Assert.ThrowsAsync<InvalidDataException>(()=>old.AdvanceAsync(old.Cases,
            (_,_,_)=>Task.FromResult(Entry("wrong"))));
        await Assert.ThrowsAsync<InvalidDataException>(()=>old.AdvanceAsync(
            new Dictionary<string,RepositoryReplayCase>{{"t",Entry("x") with {Repository="other"}}},Replay));
    }
}

public class RepositoryTransferGateTests
{
    [Fact]
    public void RepeatsNeverInflateIndependentWinsAndIncompleteCostsVeto()
    {
        var trials=Enumerable.Range(0,8).SelectMany(i=>Enumerable.Range(0,2).Select(j=>
            new RepositoryTransferPair($"repo{i}",j,i==0,true,1,2))).ToArray();
        var decision=RepositoryTransferGate.Compare(trials,[],4);
        Assert.True(decision.Eligible);
        Assert.Equal(7,decision.Wins);
        Assert.False(RepositoryTransferGate.Compare(trials[..12],[],4).Eligible);
        Assert.False(RepositoryTransferGate.Compare(trials.Select(t=>t with {CandidateCost=9}),[],4).Eligible);
        trials[0]=trials[0] with {CandidateCost=null};
        Assert.False(RepositoryTransferGate.Compare(trials,[],4).Eligible);
        Assert.Throws<InvalidDataException>(()=>RepositoryTransferGate.Compare(trials,["Repo1"],4));
        Assert.Throws<InvalidDataException>(()=>RepositoryTransferGate.Compare(trials[..^1],[],4));
    }
}
