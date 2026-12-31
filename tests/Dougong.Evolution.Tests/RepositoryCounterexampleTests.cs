namespace Dougong.Evolution.Tests;

public class RepositoryCounterexampleTests
{
    private static RepositoryProbe[] Suite(string prefix)=>[
        new(prefix+"a","bad","ok"),new(prefix+"b","ok","ok"),new(prefix+"ccc","ok","ok")];

    [Fact]
    public async Task SideEffectIsExposedAndRevisedOnOriginal()
    {
        var seen=new List<RepositoryRevision>();
        var result=await RepositoryCounterexamples.SearchAsync(Suite(""),Suite("hidden"),3,
            (r,_)=>{seen.Add(r);return Task.FromResult("op"+r.Round);},
            (op,_)=>Task.FromResult<string?>(op+" applied"),
            (patch,x,_)=>Task.FromResult<string?>(patch=="op1 applied" && x!="a"?"broken":"ok"));
        Assert.Equal("op2 applied",result.VerifiedPatch);
        Assert.Equal(2,result.Attempts[0].Regressions);
        Assert.Equal(2,seen.Count);
        Assert.Equal("op1",seen[1].Previous);
        var w=Assert.Single(seen[1].Witnesses);
        Assert.Equal(RepositoryMismatch.Regression,w.Kind);
        Assert.Equal("b",w.Probe.Input);
    }

    [Fact]
    public async Task HiddenRejectionTerminatesWithoutRetry()
    {
        var result=await RepositoryCounterexamples.SearchAsync(Suite(""),Suite("hidden"),4,
            (r,_)=>Task.FromResult("op"),(op,_)=>Task.FromResult<string?>("patch"),
            (p,x,_)=>Task.FromResult<string?>(x=="hiddena"?"bad":"ok"));
        Assert.Null(result.VerifiedPatch);
        Assert.Equal(1,Assert.Single(result.Attempts).Unfixed);
    }

    [Fact]
    public async Task MissingAndOverlappingEvidenceFailClosed()
    {
        foreach(var prefix in new[]{"","hidden"})
            await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryCounterexamples.SearchAsync(
                Suite(""),Suite(prefix),2,(r,_)=>Task.FromResult("op"),
                (op,_)=>Task.FromResult<string?>("patch"),(p,x,_)=>Task.FromResult<string?>(null)));
    }

    [Fact]
    public async Task DuplicateOperatorDoesNotExecuteTwice()
    {
        int calls=0;
        var result=await RepositoryCounterexamples.SearchAsync(Suite(""),Suite("hidden"),2,
            (r,_)=>Task.FromResult("same"),(op,_)=>{calls++;return Task.FromResult<string?>("patch");},
            (p,x,_)=>Task.FromResult<string?>("new error"));
        Assert.Equal(1,calls);
        Assert.Equal(1,result.Attempts[0].Divergent);
        Assert.Null(result.VerifiedPatch);
    }
}
