using System.Text.Json;

namespace Dougong.Evolution.Tests;

public class RepositoryCoordinationTests
{
    private static readonly Dictionary<string,string> Files = new()
    {
        ["base.cs"]="class Registry {}",
        ["nested.cs"]="class Caller {\n    void Execute() {}\n}",
        ["flat.cs"]="void Execute() {}"
    };
    private static readonly RepositoryRepairTask TaskRow = new("sample","Atomic nested cleanup",
        new(){["base.cs"]=["class Registry"],["nested.cs"]=["void Execute"],["flat.cs"]=["void Execute"]},
        new(".",new string('a',40),Files.Keys.ToArray(),[]));
    private static readonly RepositoryLesson Lesson = new(new string('b',40),"nested atomic cleanup",
        "class Guard {}",[true,false],[true,true]);
    private static JsonElement Insert(string shared) => JsonSerializer.SerializeToElement(new { group0=shared,group1="[Guard]" });

    [Fact]
    public void ReusesOnlyTheExplicitlyRequestedGroupAndKeepsEachAnchor()
    {
        var plan=new RepositoryCoordination(TaskRow,Files,[Lesson]);
        var edits=plan.Expand(Insert("$history"));
        Assert.Equal(Lesson.Commit,Assert.Single(plan.Evidence));
        Assert.Equal("class Guard {}\nclass Registry {}",edits[0].Text);
        Assert.Equal("    [Guard]\n    void Execute() {}",edits[1].Text);
        Assert.Equal("[Guard]\nvoid Execute() {}",edits[2].Text);
        Assert.Equal(2,edits[1].Start);
        Assert.Equal(2,edits[1].End);
    }

    [Fact]
    public void ColdAndWarmAllowIdenticalFreeformEdits()
    {
        var cold=new RepositoryCoordination(TaskRow,Files,[]);
        var warm=new RepositoryCoordination(TaskRow,Files,[Lesson]);
        Assert.Equal(cold.Schema.GetRawText(),warm.Schema.GetRawText());
        Assert.Equal(cold.Expand(Insert("record Guard();")),warm.Expand(Insert("record Guard();")));
        Assert.DoesNotContain(Lesson.Change,cold.Prompt);
        Assert.Throws<InvalidDataException>(()=>cold.Expand(Insert("$history")));
    }

    [Fact]
    public void RejectsOverlapTiesUnrelatedAndUnwitnessedHistory()
    {
        RepositoryLesson[][] histories=[
            [Lesson with { Commit=TaskRow.Plan.BaseCommit }],
            [Lesson,Lesson with { Commit=new string('c',40) }],
            [Lesson with { Summary="other external state" }],
            [Lesson with { Before=[true,true] }],
            [Lesson with { After=[false,true] }]
        ];
        foreach(var history in histories)
            Assert.Empty(new RepositoryCoordination(TaskRow,Files,history).Evidence);
    }

    [Fact]
    public void RejectsAmbiguityAndPartialSubmissions()
    {
        var files=new Dictionary<string,string>(Files){["flat.cs"]="void Execute() {}\nvoid Execute(int n) {}"};
        Assert.Throws<InvalidDataException>(()=>new RepositoryCoordination(TaskRow,files,[]));
        var plan=new RepositoryCoordination(TaskRow,Files,[]);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(JsonSerializer.SerializeToElement(new { group0="a" })));
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Insert("   ")));
    }

    [Fact]
    public void ActivationKeepsFirstSubmissionAndTogglesOnlyHistory()
    {
        var digest=new string('d',64);
        var campaign=new RepositoryCampaign(digest,(_,_)=>throw new NotSupportedException(),_=>[],coordinated:true);
        foreach(var reuse in new[]{false,true})
        {
            var policy=campaign.Policy(reuse);
            Assert.True(RepositoryCampaign.UsesCoordination(policy,digest));
            Assert.Equal((reuse,false,false),RepositoryCampaign.ReadSettings(policy,digest));
            Assert.Equal((true,false),RepositoryCampaign.ReadSubmission(policy,digest));
            Assert.False(RepositoryCampaign.UsesFlow(policy,digest));
        }
    }

    [Fact]
    public void RemovesOnlyAnExactEchoOfTheSubmittedAnchor()
    {
        var plan=new RepositoryCoordination(TaskRow,Files,[]);
        var edits=plan.Expand(Insert("class Helper {}\nclass Registry {}"));
        Assert.Equal("class Helper {}\nclass Registry {}",edits[0].Text);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Insert("class Registry {}")));
        Assert.StartsWith("class RegistryV2 {}",plan.Expand(Insert("class RegistryV2 {}"))[0].Text);
    }

    [Fact]
    public void LearnsOnlyAnInsertionBoundToBothOriginalCheckLogs()
    {
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            RepositoryRepairRun Trial(bool passed)
            {
                var dir=temp.CreateSubdirectory(passed?"pass":"fail").FullName;
                var patch=Path.Combine(dir,"candidate.diff");
                File.WriteAllText(patch,passed?"@@ -1 +1,2 @@\n+class Guard {}\n class Registry {}\n":"@@ -1 +1,2 @@\n+fail\n class Registry {}\n");
                var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(patch)));
                SdkRepositoryCheckResult Check(string phase,bool ok)
                {
                    var path=Path.Combine(dir,phase+".json");
                    File.WriteAllText(path,JsonSerializer.Serialize(new{exitCode=ok?0:10,timedOut=false,truncated=false,output=ok?"[true,true]":"[true,false]"}));
                    return new("behavior",phase,ok?0:10,false,path,1);
                }
                return new("sample",passed,[],[100],1,new(dir,passed?SdkPatchValidationOutcome.ReviewReady:SdkPatchValidationOutcome.Rejected,
                    Lesson.Commit,hash,dir,[Check("baseline",false),Check("candidate",passed)],passed,true,"review"));
            }
            var a=Trial(false);
            var b=Trial(true);
            Assert.Equal(Lesson.Commit,RepositoryCoordination.Learn(a,b,Lesson.Summary,Lesson.Change).Commit);
            Assert.Throws<InvalidDataException>(()=>RepositoryCoordination.Learn(a,b,Lesson.Summary,"class Other {}"));
            File.AppendAllText(Path.Combine(a.Validation.Directory,"candidate.diff"),"drift");
            Assert.Throws<InvalidDataException>(()=>RepositoryCoordination.Learn(a,b,Lesson.Summary,Lesson.Change));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void ExactHostContractUsesOneBoundGroupAndLeavesOthersToTheModel()
    {
        const string rule="Atomic nested cleanup releases active registrations before callbacks.";
        var task=TaskRow with { Problem=rule,SharedContract=rule,SharedAnchor="class Registry" };
        var sample=Lesson with { Summary=rule };
        var plan=new RepositoryCoordination(task,Files,[sample]);
        Assert.Equal("group0",plan.BoundGroup);
        Assert.DoesNotContain("group0",plan.Schema.GetRawText());
        var edits=plan.Expand(JsonSerializer.SerializeToElement(new {group1="[Guard]"}));
        Assert.Equal("class Guard {}\nclass Registry {}",edits[0].Text);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Insert("override")));
        Assert.Null(new RepositoryCoordination(task,Files,[sample with {Summary=rule+"!"}]).BoundGroup);
        Assert.Null(new RepositoryCoordination(task,Files,[sample,sample]).BoundGroup);
        Assert.Throws<InvalidDataException>(()=>new RepositoryCoordination(task with {Problem="Other"},Files,[sample]));
    }

    [Fact]
    public void OneLineSitesCannotInjectASecondMethodOrTruncateSharedCode()
    {
        var plan=new RepositoryCoordination(TaskRow with {SingleLineAnchors=["void Execute"]},Files,[]);
        var edits=plan.Expand(JsonSerializer.SerializeToElement(new {
            group0="class A {}\nclass B {}", group1="\n    [Guard]\n    void Other() {}"
        }));
        Assert.Equal("class A {}\nclass B {}\nclass Registry {}",edits[0].Text);
        Assert.Equal("    [Guard]\n    void Execute() {}",edits[1].Text);
        Assert.Equal("[Guard]\nvoid Execute() {}",edits[2].Text);
        Assert.Throws<InvalidDataException>(()=>new RepositoryCoordination(TaskRow with {SingleLineAnchors=["missing"]},Files,[]));
    }
}
