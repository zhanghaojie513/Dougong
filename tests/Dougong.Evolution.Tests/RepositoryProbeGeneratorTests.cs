namespace Dougong.Evolution.Tests;

public class RepositoryProbeGeneratorTests
{
    [Fact]
    public async Task GeneratedRegressionDrivesRevisionWithoutPrivateInput()
    {
        Task<string?> Identity(string s,CancellationToken _)=>Task.FromResult<string?>(s);
        var probes=await RepositoryProbeGenerator.ExpandAsync(["x","😀"],["hidden","held"],16,
            (x,_)=>Task.FromResult<string?>(x==""?"wrong":x),Identity);
        Assert.Contains(probes,p=>p.Input=="😀😀");
        Assert.DoesNotContain(probes,p=>p.Input is "x" or "😀" or "held" or "hidden");
        var result=await RepositoryCounterexamples.SearchAsync(probes,
            [new("hidden","wrong","hidden"),new("held","held","held")],2,
            (r,_)=>Task.FromResult(r.Witnesses.Count==0?"first":"revised"),
            (s,_)=>Task.FromResult<string?>(s),
            (s,x,_)=>Task.FromResult<string?>(s=="first" && x=="xx"?"regression":x));
        Assert.Equal("revised",result.VerifiedPatch);
        Assert.Equal(1,result.Attempts[0].Regressions);
    }

    [Fact]
    public async Task RefusesDriftAndOverlappingSeeds()
    {
        int counter=0;
        foreach(string[] excluded in new string[][]{[],["a"]})
            await Assert.ThrowsAsync<InvalidDataException>(()=>RepositoryProbeGenerator.ExpandAsync(
                ["a"],excluded,2,(x,_)=>Task.FromResult<string?>(x),
                (_,_)=>Task.FromResult<string?>((counter++).ToString())));
    }
}
