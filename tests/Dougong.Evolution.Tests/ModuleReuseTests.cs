using System.Security.Cryptography;
using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class ModuleReuseTests
{
    private static string Pin(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    private static HarnessBehavior Row(string file,int input,int expected,bool compose=false)=>
        new(file,JsonSerializer.SerializeToElement(input),JsonSerializer.SerializeToElement(expected))
            {Via=compose?["inc.js"]:null};

    private static HarnessProjectCatalog Catalog(bool brokenPath=false,bool hiddenMismatch=false,bool missingPath=false)
    {
        HarnessBehavior[] cases=[
            Row("inc.js",1,2),Row("doubleIt.js",1,2),
            Row("inc.js",2,3),Row("doubleIt.js",2,4),
            Row("inc.js",3,4),Row("doubleIt.js",3,6),
            Row("doubleIt.js",1,brokenPath?5:4,true),Row("doubleIt.js",2,6,true),
            Row("inc.js",4,5),Row("doubleIt.js",4,8),Row("doubleIt.js",4,hiddenMismatch?9:10,!missingPath),
            Row("inc.js",5,6)];
        if(missingPath) cases[10]=Row("inc.js",7,8);
        var p=new HarnessProject("new-task","increment then double",new(){
            ["inc.js"]="function inc(x){return 0}",["doubleIt.js"]="function doubleIt(x){return 0}"},cases[..2],[]);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{new HarnessIndependentEvidence(p.Id,"origin",p.Requirement,cases)});
        return HarnessProjectCatalog.WithIndependentScoring([p],bytes,Pin(bytes),structuralReview:true);
    }

    private static HarnessModuleRepair[] History()=>[
        new("one",Guid.NewGuid().ToString("N"),"function plus(x){return x}","function plus(x){return x+1}",[Row("plus.js",2,3)]),
        new("two",Guid.NewGuid().ToString("N"),"function twice(x){return x}","function twice(x){return x*2}",[Row("twice.js",3,6)])];
    private static HarnessProjectCatalog Bind(HarnessProjectCatalog catalog,HarnessModuleRepair[] history)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(history);
        return catalog.WithModuleRepairs(bytes,Pin(bytes));
    }

    [Fact]
    public void RequiresCoverageAndComposition()
    {
        Assert.Throws<InvalidDataException>(()=>Catalog(missingPath:true));
        Assert.Null(Bind(Catalog(brokenPath:true),History()).PreviewModules("new-task"));
    }

    [Fact]
    public void PrivateCasesCanVetoButCannotChangeProposal()
    {
        var plain=Catalog();
        Assert.Null(plain.PreviewModules("new-task"));
        var approved=Bind(plain,History());
        var hidden=Bind(Catalog(hiddenMismatch:true),History());
        var files=approved.PreviewModules("new-task")!;
        Assert.NotEqual(plain.Digest,approved.Digest);
        Assert.Equal(files,hidden.PreviewModules("new-task"));
        Assert.Equal(4,approved.Review("new-task",files).Private);
        Assert.Equal(3,hidden.Review("new-task",files).Private);
    }

    [Fact]
    public void RejectsBadProvenanceAndNonRepairs()
    {
        var plain=Catalog();
        var h=History();
        Assert.Throws<InvalidDataException>(()=>plain.WithModuleRepairs(JsonSerializer.SerializeToUtf8Bytes(h),"wrong"));
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0],h[0]]));
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0],h[1] with {EvidenceId=h[0].EvidenceId}]));
        _=Bind(plain,[h[0],h[1] with {EvidenceId=h[0].EvidenceId,TaskId=h[0].TaskId}]);
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0] with {TaskId="new-task"}]));
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0] with {After=h[0].Before}]));
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0] with {Before=h[0].After}]));
        Assert.Throws<InvalidDataException>(()=>Bind(plain,[h[0] with {After=h[0].After+";function extra(){}"}]));
    }

    [Fact]
    public void AbstainsOnAmbiguity()
    {
        var h=History();
        var other=h[0] with {TaskId="three",EvidenceId=Guid.NewGuid().ToString("N"),After="function plus(x){return 1+x}"};
        Assert.Null(Bind(Catalog(),[..h,other]).PreviewModules("new-task"));
    }

    [Fact]
    public void PreservesPassingSourceAndHonorsCancellation()
    {
        var catalog=Bind(Catalog(),History());
        var submitted=new Dictionary<string,string>{{"inc.js","function inc(n){return 1+n}"},{"doubleIt.js","function doubleIt(n){return n}"}};
        var repair=catalog.PreviewSubmissionRepair("new-task",submitted)!;
        Assert.Equal(submitted["inc.js"],repair["inc.js"]);
        Assert.NotEqual(submitted["doubleIt.js"],repair["doubleIt.js"]);
        Assert.Null(catalog.PreviewSubmissionRepair("new-task",repair));
        Assert.Throws<OperationCanceledException>(()=>catalog.PreviewModules("new-task",new CancellationToken(true)));
    }

    [Fact]
    public void ExportOnlyFinishedDevelopmentSourcesWithoutPrivateLabels()
    {
        var catalog=Catalog();
        var id=Pin(System.Text.Encoding.UTF8.GetBytes(catalog.Example("new-task").Key));
        var evidenceId=Guid.NewGuid().ToString("N");
        var result=new { completed=true, evidenceId, executionEvidence=new { behaviorPassed=4 } };
        var journal=new { stage="finished", parentRun=(string?)null, plan=new {developmentTasks=new[]{new{id}}},
            trials=new[]{new {taskId="reserved",result},new {taskId=id,result}} };
        var changed=Bind(catalog,History()).PreviewModules("new-task")!;
        int calls=0;
        var bytes=catalog.ExportModuleRepairs(JsonSerializer.SerializeToElement(journal),key=>{
            Assert.Equal(evidenceId,key);
            calls++;
            return changed;
        });
        Assert.Equal(1,calls);
        var archive=JsonSerializer.Deserialize<HarnessModuleRepair[]>(bytes)!;
        Assert.Equal(2,archive.Length);
        Assert.All(archive,r=>Assert.All(r.PublicCases,t=>Assert.InRange(t.Input.GetInt32(),1,3)));
        Assert.Throws<InvalidDataException>(()=>catalog.ExportModuleRepairs(
            JsonSerializer.SerializeToElement(journal with {stage="running"}),_=>changed));
        Assert.Throws<InvalidDataException>(()=>catalog.ExportModuleRepairs(
            JsonSerializer.SerializeToElement(journal with {parentRun="transfer"}),_=>changed));
    }

    [Fact]
    public void ReusesConversionOnlyAfterCounterfactualReplay()
    {
        static HarnessBehavior Text(string file,string input,object expected)=>new(file,
            JsonSerializer.SerializeToElement(input),JsonSerializer.SerializeToElement(expected));
        var training=new HarnessModuleRepair("index",Guid.NewGuid().ToString("N"),
            "function head(s){return s[0]}","function head(s){return Array.from(s)[0]}",[Text("head.js","🛰a","🛰")]);
        var task=new HarnessProject("count-codepoints","length and double",new(){
            ["size.js"]="function size(s){return null}",["fold.js"]="function fold(x){return null}"},
            [Text("size.js","🌱",1),Text("size.js","abc",3),Text("size.js","",0),Row("fold.js",1,2),
                Text("fold.js","🌿",2) with {Via=["size.js"]}],
            [Text("size.js","𠮷x",2),Row("fold.js",2,4)]);
        var files=new Dictionary<string,string>{{"size.js","function size(s){return s.length}"},{"fold.js","function fold(x){return 2*x}"}};
        var plain=new HarnessProjectCatalog([task]);
        var catalog=Bind(plain,[training]);
        var proposal=catalog.PreviewSubmissionRepair(task.Id,files)!;
        Assert.Equal(2,catalog.Review(task.Id,proposal).Private);
        Assert.Equal(files["fold.js"],proposal["fold.js"]);
        var unrelated=training with {Before="function head(s){return 0}"};
        Assert.Null(Bind(plain,[unrelated]).PreviewSubmissionRepair(task.Id,files));
    }
}
