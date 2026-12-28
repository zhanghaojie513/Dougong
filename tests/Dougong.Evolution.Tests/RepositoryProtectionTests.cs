using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public class RepositoryProtectionTests
{
    [Fact]
    public void ProtectionIncludesDependenciesOutsidePromptAndRejectsStaleCoordinates()
    {
        var graph=new RepositoryCallGraph();
        var root=new Site("pay.py",1,"settle");
        graph.AddFile(root.Path,["from .fees import charge as debit"]);
        graph.Add(root,["    return tax(x) + discount(x) + debit(x)"]);
        graph.Add(new(root.Path,3,"tax"),[]);
        graph.Add(new(root.Path,5,"discount"),[]);
        var external=new Site("fees.py",9,"charge");
        graph.AddFile(external.Path,[]);
        graph.Add(external,[]);
        var visible=graph.Expand([root],out var direct);
        Assert.Equal(2,visible.Length);
        Assert.Equal(3,direct.Length);
        var required=RepositoryProtection.Required([root],direct,
            new([new(root.Path,root.Name,1,2)],"sole-site",root.Name));
        Assert.Contains(external,required);
        var plan=new SdkPatchValidationPlan("repo",new string('a',40),["pay.py"],[])
        {
            NonTargetChecks=required.Select((site,i)=>new SdkRepositoryCheck($"guard-{i}","/stub",[]){Protects=site}).ToArray()
        };
        RepositoryProtection.Verify(plan,required);
        var stale=plan.NonTargetChecks.Select(c=>c.Protects==external?c with {Protects=external with {Line=10}}:c).ToArray();
        Assert.Throws<InvalidDataException>(()=>RepositoryProtection.Verify(plan with {NonTargetChecks=stale},required));
    }

    [Fact]
    public void AmbiguousChoiceRequiresBothCandidatesWithoutConsultingAnswerKeys()
    {
        Site[] sites=[new("stock.py",1,"reserve"),new("stock.py",5,"release")];
        var required=RepositoryProtection.Required(sites,[],new([],"single-choice",null));
        Assert.Equal(sites,required);
    }

    [Theory]
    [InlineData("Allocate must raise ValueError for capacity below zero.",true)]
    [InlineData("Allocate must raise ValueError for capacity less than zero.",true)]
    [InlineData("Allocate must not raise ValueError for capacity below zero.",false)]
    [InlineData("Allocate must raise ValueError for capacity not below zero.",false)]
    [InlineData("Allocate must raise TypeError for capacity below zero.",false)]
    public void EquivalentTriggersRespectEffectAndPolarity(string issue,bool applies)
    {
        var history=new RepositoryLesson(new string('c',40),"Reject negative sizes.",
            "+    if n < 0:\n+        raise ValueError()",[false,true],[true,true]);
        var index=new RepositorySemanticIndex("control",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(history.Summary)]=[1,0]});
        var view=new RepositoryUpstream([new("pool.py",1,"allocate")],
            new Dictionary<string,string>{{"pool.py","def allocate(capacity):\n    return bytearray(capacity)"}},
            issue,[history],true,index,[]);
        Assert.Equal(applies,view.Evidence.Length==1);
        Assert.Equal(applies,view.Suggestion!=null);
    }
}
