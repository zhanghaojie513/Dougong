namespace Dougong.Evolution.Tests;

public sealed class RepositoryCoverageTests
{
    private static readonly string Commit=new('b',40);
    private static readonly string Index=string.Join("\n",new[]{
        "src/a.py:1:def entry(value):","src/a.py:2:    return helper(value)",
        "src/b.py:7:def helper(","src/b.py:8:    x,","src/b.py:9:):",
        "src/b.py:10:    if x:","src/b.py:11:        return True",
        "tests/oracle.py:1:def oracle():","tests/oracle.py:2:    return True"
    }.Select(s=>Commit+":"+s));
    private static RepositoryCoverage Trace()=>new(Commit,[
        new("failure",false,new(){{"src/a.py",[2]},{"src/b.py",[10,11]},{"tests/oracle.py",[2]}}),
        new("pass",true,new(){{"src/a.py",[2]},{"src/b.py",[10]}})]);
    [Fact]
    public void FailingBranchRanksAboveSharedCallerAndExcludesTests()
    {
        var sites=RepositorySymptoms.Locate(Index,"unrelated symptom",out _,out _,out var ranked,Trace());
        Assert.Equal("helper",sites[0].Name);
        Assert.Equal(1,ranked[0].Score);
        Assert.Equal(2,ranked.Length);
        Assert.True(ranked[1].Score<1);
    }
    [Fact]
    public void RejectsStaleCoverageDuplicateLinesAndMissingControls()
    {
        var t=Trace();
        Assert.Throws<InvalidDataException>(()=>t.Validate(new string('a',40)));
        Assert.Throws<InvalidDataException>(()=>(t with {Tests=[t.Tests[0]]}).Validate(Commit));
        t.Tests[0].Lines["src/b.py"]=[11,11];
        Assert.Throws<InvalidDataException>(()=>t.Validate(Commit));
    }
    [Fact]
    public void UnmappedFailureDoesNotSilentlyFallBackToTextSearch()
    {
        var t=Trace();
        t.Tests[0].Lines.Clear();
        t.Tests[0].Lines.Add("other.py",[22]);
        Assert.Throws<InvalidDataException>(()=>RepositorySymptoms.Locate(Index,"helper",out _,out _,out _,t));
    }
}
