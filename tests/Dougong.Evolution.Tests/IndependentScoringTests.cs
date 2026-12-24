using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class IndependentScoringTests
{
    private static (HarnessProject Task,HarnessIndependentEvidence Evidence) Pair(int index = 0)
    {
        var cases = Enumerable.Range(0,12).Select(n =>
        {
            var x = (n < 8 ? n : 123448+n) + 20*index;
            return new HarnessBehavior("twice.js",JsonSerializer.SerializeToElement(x),JsonSerializer.SerializeToElement(x*2));
        }).ToArray();
        var p = new HarnessProject("twice-"+index,"Double the number for fixture "+index,
            new(){["twice.js"]="function twice(x){return x} // "+index},cases[..2],[]);
        return (p,new(p.Id,"external/"+index,p.Requirement,cases));
    }

    private static HarnessProjectCatalog Build(HarnessProject p,HarnessIndependentEvidence record)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[]{record});
        return HarnessProjectCatalog.WithIndependentScoring([p],bytes,Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Fact]
    public void PinBindsTheIndependentCasesAndPublicTask()
    {
        var (p,record) = Pair();
        var data = JsonSerializer.SerializeToUtf8Bytes(new[]{record});
        var pin = Convert.ToHexString(SHA256.HashData(data));
        data[^1] = 32;
        Assert.Throws<InvalidDataException>(()=>HarnessProjectCatalog.WithIndependentScoring([p],data,pin));
        Assert.Throws<InvalidDataException>(()=>Build(p with { Requirement="Other task" },record));
        Assert.Throws<InvalidDataException>(()=>Build(p with { Tests=record.Cases[8..] },record));
        Assert.Throws<InvalidDataException>(()=>Build(p,record with {Cases=record.Cases[..11]}));
        Assert.Throws<InvalidDataException>(()=>Build(p,record with {Cases=[..record.Cases[..11],record.Cases[4]]}));
        Assert.Throws<InvalidDataException>(()=>Build(p,record with {Cases=[..record.Cases[..11],
            record.Cases[0] with { Input=JsonSerializer.Deserialize<JsonElement>("0.00") }]}));
    }

    [Fact]
    public void RenamingAndReorderingDoesNotProduceFreshEvidence()
    {
        var (first,evidence)=Pair();
        var (second,other)=Pair(1);
        var reversed=evidence.Cases.Reverse().ToArray();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{evidence,other with {Cases=reversed}});
        Assert.Throws<InvalidDataException>(()=>HarnessProjectCatalog.WithIndependentScoring(
            [first,second with {Examples=reversed[..2]}],bytes,Convert.ToHexString(SHA256.HashData(bytes))));
    }

    [Fact]
    public void IndependentEvidenceVetoesUnanimousWrongAnswer()
    {
        var (p,record) = Pair();
        var digest = HarnessOpenVerifier.RequestHash(new(p.Id,p.Requirement,p.Examples));
        HarnessVerifierProgram Program(string code) => new(digest,code,10,1);
        var verifier = new HarnessOpenVerifier(Program("function generate(){return [9,10,11,12,13,14]}"),"")
        {
            Consensus=new(Program("function reference(x){return x<100?x+x:x}"),
                Program("function reference(y){return y>=100?y:2*y}"),
                Program("function valid(p){return p[1]===p[0]*(p[0]>=100?1:2)}"))
        };
        p = p with { OpenVerifier=verifier };
        Assert.Equal(6,verifier.Compile(p).Length);
        Assert.Equal(new HarnessAgreement(8,4,0),HarnessProjectCatalog.AuditConsensus(p,record.Cases));
        var error = Assert.Throws<InvalidDataException>(()=>Build(p,record));
        Assert.Contains("contradicted",error.Message);
        Assert.DoesNotContain("123456",error.Message);
    }

    [Fact]
    public void WithheldCasesStaySeparateAndSnapshotIsImmutable()
    {
        var (p,record) = Pair();
        var catalog=Build(p,record);
        Array.Clear(record.Cases);
        Assert.Equal(6,catalog.DerivedCount(p.Id));
        Assert.DoesNotContain("123456",catalog.Example(p.Id).Prompt);
        Assert.Equal((2,0,6),catalog.Review(p.Id,new Dictionary<string,string>
            {["twice.js"]="function twice(x){return x>100?0:2*x}"}));
        Assert.Equal((2,4,6),catalog.Review(p.Id,new Dictionary<string,string>
            {["twice.js"]="function twice(x){return 2*x}"}));
    }

    [Fact]
    public void RepairUsesOnlyPublicWitnessesAndRequiresIndependentSupport()
    {
        HarnessProjectCatalog Make(string id, double k,bool corrupt=false)
        {
            var examples=new[]{1d,10,0,0.125,37,10000,1000000,100000000,2,3,4,5}
                .Select((x,i)=>new HarnessBehavior("rate.js",JsonSerializer.SerializeToElement(x),
                    JsonSerializer.SerializeToElement(i>=8 ? -123456d : corrupt && i==6 ? 0 : Math.Round(x*k,6)))).ToArray();
            var task=new HarnessProject(id,"Apply a rate",new(){["rate.js"]="function rate(x){return 0}"},examples[..2],[]);
            var data=JsonSerializer.SerializeToUtf8Bytes(new[]{new HarnessIndependentEvidence(id,"test",task.Requirement,examples)});
            return HarnessProjectCatalog.WithIndependentScoring([task],data,Convert.ToHexString(SHA256.HashData(data)),structuralReview:true);
        }
        var prior=new[]{"alpha","beta"}.Select((id,i)=>Make(id,1.23456789+i)
            .LearnRepair(id,Guid.NewGuid().ToString("N"),"function rate(x){return 2*x}",300,0)).ToArray();
        Assert.All(prior,r=>Assert.Equal("proportional-round",r.Rule));
        var bytes=JsonSerializer.SerializeToUtf8Bytes(prior);
        var pin=Convert.ToHexString(SHA256.HashData(bytes));
        var catalog=Make("test",3.32199127).WithRepairExperience(bytes,pin);
        Assert.Null(catalog.PreviewRepair("test",false).Source);
        var review=catalog.PreviewRepair("test");
        Assert.Equal(2,review.EvidenceIds.Length);
        Assert.Equal((2,0,6),catalog.Review("test",new Dictionary<string,string>{{"rate.js",review.Source!}}));
        Assert.Null(Make("other",3.32199127,true).WithRepairExperience(bytes,pin).PreviewRepair("other").Source);
        var patch=catalog.DiagnoseLocal("test","function rate(x){return Number((x*3.32).toFixed(6))}");
        Assert.NotNull(patch.Patch);
        Assert.Contains("numeric",patch.Causes);
    }

    [Fact]
    public void CounterfactualMustRepairTheFaultWithoutBreakingPassingRows()
    {
        var (p,r)=Pair();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{r});
        var catalog=HarnessProjectCatalog.WithIndependentScoring([p],bytes,
            Convert.ToHexString(SHA256.HashData(bytes)),structuralReview:true);
        var d=catalog.DiagnoseLocal(p.Id,"function twice(x){return x<7 ? 2*x : 0}");
        Assert.Equal([7],d.FailedChecks);
        Assert.Contains("<=",JsonSerializer.Deserialize<string[]>(d.Patch![2..])![1]);
        Assert.Null(catalog.DiagnoseLocal(p.Id,"function twice(x){return x<4 ? 2*x : 0}").Patch);
        Assert.Contains("syntax-or-entry",catalog.DiagnoseLocal(p.Id,"function t(").Causes);
    }

    private static byte[] History(string second="prior-b") =>
        JsonSerializer.SerializeToUtf8Bytes(new HarnessRepairObservation[]{
            new("prior-a",Guid.NewGuid().ToString("N"),3600,2,[JsonValueKind.Number]),
            new(second,Guid.NewGuid().ToString("N"),4000,0,[])});

    [Fact]
    public void RepairMemoryRejectsTamperingDuplicatesAndCurrentTasks()
    {
        var (p,r)=Pair();
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{r});
        var catalog=HarnessProjectCatalog.WithIndependentScoring([p],bytes,
            Convert.ToHexString(SHA256.HashData(bytes)),structuralReview:true);
        foreach (var bad in new[]{History(p.Id),History("prior-a")})
            Assert.Throws<InvalidDataException>(()=>catalog.WithRepairExperience(bad,Convert.ToHexString(SHA256.HashData(bad))));
        var h=History();
        var pin=Convert.ToHexString(SHA256.HashData(h));
        Assert.NotEqual(catalog.Digest,catalog.WithRepairExperience(h,pin).Digest);
        h[2]^=1;
        Assert.Throws<InvalidDataException>(()=>catalog.WithRepairExperience(h,pin));
    }

    [Theory]
    [InlineData(false,"Promoted",2,false)]
    [InlineData(false,"Promoted",2,true)]
    [InlineData(true,"NoImprovement",1,false)]
    [InlineData(true,"NoImprovement",1,true)]
    public async Task IndependentServiceRequiresRealPrivateGain(bool publicOnly,string stage,int revision,bool retry)
    {
        var folder = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        try
        {
            var pairs = Enumerable.Range(0,12).Select(Pair).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(pairs.Select(x=>x.Evidence));
            var catalog = HarnessProjectCatalog.WithIndependentScoring(pairs.Select(x=>x.Task),bytes,
                Convert.ToHexString(SHA256.HashData(bytes)),structuralReview:retry);
            if (retry)
            {
                var h=History();
                catalog=catalog.WithRepairExperience(h,Convert.ToHexString(SHA256.HashData(h)));
            }
            using var model = new Client(publicOnly,retry);
            var service = await catalog.OpenAsync(folder,"test",model,u=>new(u.TotalTokenCount,null,"PLAN"));
            foreach (var pair in pairs.Take(2)) await service.ReserveAsync(catalog.Example(pair.Task.Id));
            foreach (var pair in pairs.Skip(2))
                Assert.True((await service.ServeAsync(pair.Task.Id,catalog.Example(pair.Task.Id))).Recorded);
            var cycle = await service.AdvanceAsync();
            var journal = await new HarnessBundleStore(Path.Combine(folder,"store")).ReadRunJournalAsync(cycle.RunId!);
            Assert.Equal(stage,cycle.Stage);
            if (retry)
            {
                JsonElement Boundary(string id)=>JsonSerializer.Deserialize<JsonElement>(
                    File.ReadAllBytes(Path.Combine(folder,"boundaries",id+".json")));
                var export=catalog.ExportRepairExperience(journal,Boundary);
                var records=JsonSerializer.Deserialize<HarnessRepairObservation[]>(export)!;
                Assert.Equal(10,records.Length);
                Assert.DoesNotContain(records,r=>pairs.Take(2).Any(p=>p.Task.Id==r.TaskId));
                Assert.All(records,r=>Assert.Equal(publicOnly ? 2 : 1,r.Rejections));
                Assert.DoesNotContain("expected",System.Text.Encoding.UTF8.GetString(export));
                var rows=Directory.GetFiles(Path.Combine(folder,"boundaries"),"*.json")
                    .Select(f=>JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(f)))
                    .Where(t=>t.GetProperty("reviewBeforeSubmit").GetBoolean()).ToArray();
                Assert.Equal(publicOnly ? 10 : 12,rows.Length);
                foreach (var row in rows)
                {
                    Assert.True(row.GetProperty("localEdit").GetBoolean());
                    Assert.Equal(1,row.GetProperty("repairMatches").GetInt32());
                    // Replay request bills observed immediately before two truncated generations.
                    var caps=row.GetProperty("limits").Deserialize<int[]>()!;
                    Assert.Equal(publicOnly ? new[]{4072,3999,3432} : new[]{4072,4069,3569},caps);
                    Assert.True(caps[1]>2361 && caps[2]>2281);
                }
            }
            if (retry && publicOnly)
                foreach(var trial in journal.GetProperty("trials").EnumerateArray().Skip(10))
                {
                    var result=trial.GetProperty("result");
                    Assert.Equal(2,result.GetProperty("executionEvidence").GetProperty("rejectedEdits").GetInt32());
                    Assert.False(File.Exists(Path.Combine(folder,"projects",result.GetProperty("evidenceId").GetString()+".json")));
                }
            Assert.Equal(revision,(await service.ActiveAsync())!.Revision);
            Assert.Equal(publicOnly ? 20 : 24,journal.GetProperty("trials").GetArrayLength());
            Assert.Equal(2,Directory.GetFiles(Path.Combine(folder,"frozen"),"*.json",SearchOption.AllDirectories)
                .Count(f=>Path.GetFileName(f)!="plan.json"));
            Assert.Empty(Directory.GetFiles(Path.Combine(folder,"reserved")));
        }
        finally { if(Directory.Exists(folder)) Directory.Delete(folder,true); }
    }

    private sealed class Client(bool publicOnly,bool retry): IChatClient
    {
        private int step;
        public void Dispose() {}
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                """{"comparison":"exact","requireJson":true,"requiredFields":[]}""")){Usage=new(){TotalTokenCount=20}});
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,[EnumeratorCancellation]CancellationToken cancellationToken=default)
        {
            var tools=options.ReadToolDeclarations().Select(t=>t.Id).ToArray();
            var baseline=tools.Length==2;
            if (baseline) await Task.Delay(12,cancellationToken);
            var text=string.Join("\n",messages.Select(m=>m.Text));
            Assert.DoesNotContain("123456",text);
            Assert.DoesNotContain("246912",text);
            var last=retry ? 3 : 2;
            var n=step++%(last+1);
            if (retry && n==2 && !baseline)
            {
                Assert.Contains("unique old substring",text);
                Assert.Contains("integer rounding",text);
                Assert.Contains("expected=",text);
                Assert.Contains("actual=",text);
                Assert.Contains("local @@ edit",text);
            }
            if(retry && publicOnly && !baseline && n==last) Assert.Contains("No submission attempts remain",text);
            if(n==last) yield return new(ChatRole.Assistant,"ack");
            else
            {
                var args=new Dictionary<string,object?>();
                if(n>0)
                {
                    var expression=retry && n==1 ? "0" : baseline ? "(x%20<2 && x<1000)?x+x:0" : publicOnly ? "x<1000?x+x:0" : "2*x";
                    // The negative campaign alternates malformed, missing, ambiguous and still-broken edits.
                    string patch=publicOnly ? ((step/4)%4) switch
                    {
                        0=>"@@[",
                        1=>"""@@["return 42","return 2*x"]""",
                        2=>"""@@["t","z"]""",
                        _=>"""@@["return 0","return 1"]"""
                    } : """@@["return 0","return 2*x"]""";
                    args["twice"]=retry && !baseline && n==2 ? patch :
                        "function twice(x){return "+expression+"}";
                }
                yield return new(ChatRole.Assistant,[new FunctionCallContent("call-"+n,n==0?"inspect_project":"submit_project",args)]);
            }
            long usage=retry && publicOnly ? n switch {0=>292,1=>822,_=>10} : 10;
            yield return new ChatResponseUpdate(ChatRole.Assistant,[new UsageContent(new(){TotalTokenCount=usage})])
                {FinishReason=n==last?ChatFinishReason.Stop:ChatFinishReason.ToolCalls};
        }
    }
}
