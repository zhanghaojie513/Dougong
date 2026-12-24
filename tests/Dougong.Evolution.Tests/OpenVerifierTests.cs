using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class OpenVerifierTests
{
    private static HarnessProject TaskData(string generator = "function generate(s){return [s[0],2,2,3,4,99999,null]}")
    {
        static HarnessBehavior Square(int n) => new("square.js", JsonSerializer.SerializeToElement(n),
            JsonSerializer.SerializeToElement((long)n*n));
        var p = new HarnessProject("squares", "Square integers", new() { ["square.js"]="function square(n){return n}" },
            [Square(1)], [Square(99999),Square(100000)]);
        var key = HarnessOpenVerifier.RequestHash(new(p.Id,p.Requirement,p.Examples));
        return p with { OpenVerifier = new(new(key,generator,32,1),
            "function reference(x){return x===null?null:x*x}") };
    }

    [Fact]
    public void ExcludesDuplicatePrivateAndInvalidInputs()
    {
        var p=TaskData();
        var probes=p.OpenVerifier!.Compile(p);
        Assert.Equal(new[]{2,3,4},probes.Select(r=>r.Input.GetInt32()));
        Assert.Equal(new[]{4,9,16},probes.Select(r=>r.Expected.GetInt32()));
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([p with { Requirement="changed" }]));
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([p with { OpenVerifier=null }]));
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([p with
            { OpenVerifier=p.OpenVerifier with { Oracle="function reference(x){return 0}" } }]));
        Assert.Throws<OperationCanceledException>(()=>p.OpenVerifier.Compile(p,new CancellationToken(true)));
    }

    [Theory]
    [InlineData("function generate(s){return [1,2,3]}")]
    [InlineData("function generate(s){return 42}")]
    [InlineData("function generate(s){return Array(129).fill(1)}")]
    public void RejectsInvalidGenerators(string code) =>
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([TaskData(code)]));

    [Theory]
    [InlineData("function square(n){return n*n}",true)]
    [InlineData("function square(n){return 1}",false)]
    public async Task OnlyReturnsRepairsPassingAllGeneratedChecks(string source,bool accepted)
    {
        var p=TaskData();
        using var client=new Writer(source);
        var catalog=new HarnessProjectCatalog([p]);
        var repair=await catalog.RepairAsync(p.Id,client);
        Assert.Equal(3,repair.FailedBefore);
        Assert.Equal(accepted,repair.Replacement!=null);
        Assert.Equal(12,repair.Tokens);
        Assert.Contains("Actual JSON",client.Data);
        Assert.DoesNotContain("99999",client.Data);
        Assert.DoesNotContain("function reference",client.Data);
        Assert.DoesNotContain("function generate",client.Data);
        Assert.Equal((1,2,3),catalog.Review(p.Id,new Dictionary<string,string>{{"square.js","function square(n){return n*n}"}}));
    }

    [Fact]
    public async Task NoModelCallForCleanSourceAndPrivateOnlyFailures()
    {
        var p=TaskData() with { Files=new() { ["square.js"]="function square(n){return n>10?0:n*n}" } };
        using var client=new Writer("unused");
        var repair=await new HarnessProjectCatalog([p]).RepairAsync(p.Id,client);
        Assert.Null(repair.Replacement);
        Assert.Empty(client.Data);
        Assert.Equal(0,repair.Tokens);
    }

    [Fact]
    public async Task GeneratorAuthorSeesOnlyPublicTaskAndRequiresUsage()
    {
        var p=TaskData();
        var request=new HarnessVerifierRequest(p.Id,p.Requirement,p.Examples);
        using var client=new Writer("```js\nfunction generate(s){return [2,3,4]}\n```");
        var code=await HarnessOpenVerifier.GenerateAsync(request,client);
        Assert.Equal("function generate(s){return [2,3,4]}",code.Source);
        Assert.Equal(JsonSerializer.Serialize(request),client.Data);
        Assert.Equal(p.OpenVerifier!.Program.RequestDigest,code.RequestDigest);
        using var incomplete=new Writer("unused",false);
        await Assert.ThrowsAsync<InvalidDataException>(()=>HarnessOpenVerifier.GenerateAsync(request,incomplete));
    }

    private static HarnessProject Blind()
    {
        var p = TaskData("function generate(s){return [1,2,3,4,5,6,7,8,9,99999]}");
        var g = p.OpenVerifier!.Program;
        var witnesses = new HarnessConsensus(
            g with {Source="function reference(x){return x*x}"},
            g with {Source="function reference(n){return Math.pow(n,2)}"},
            g with {Source="function valid(pair){return pair[1]===pair[0]**2}"});
        return p with {OpenVerifier=new HarnessOpenVerifier(g,""){Consensus=witnesses}};
    }

    [Fact]
    public async Task NoHostImplementationOrPrivateLabelsRequiredForDiagnosis()
    {
        var p=Blind() with {Tests=[]};
        var catalog=new HarnessProjectCatalog([p]);
        using var model=new Writer("function square(n){return n*n}");
        var result=await catalog.RepairAsync(p.Id,model);
        Assert.NotNull(result.Replacement);
        Assert.False(result.HasIndependentTests);
        Assert.Equal(9,result.FailedBefore);
        Assert.DoesNotContain("reference(",model.Data);
        Assert.Throws<InvalidOperationException>(()=>{ _=catalog.OpenAsync("unused","test",model,_=>throw new Exception()); });
    }

    [Theory]
    [InlineData("function valid(pair){return true}")]
    [InlineData("function valid(pair){return typeof pair[1]==='number'}")]
    [InlineData("function valid(pair){return false}")]
    public void WeakOrContradictoryPredicatesCannotAuthorizeLabels(string source)
    {
        var p=Blind();
        var verifier=p.OpenVerifier!;
        var w=verifier.Consensus!;
        Assert.Throws<InvalidDataException>(()=>(verifier with {Consensus=w with {
            Predicate=w.Predicate with {Source=source}}}).Compile(p));
    }

    [Fact]
    public void AbstainsOnConflictingInputsAndExcludesPrivateExamples()
    {
        var p=Blind();
        var v=p.OpenVerifier!;
        var w=v.Consensus!;
        var other=w.Alternative with {Source="function reference(n){return n===3?10:n*n}"};
        var probes=(v with {Consensus=w with {Alternative=other}}).Compile(p);
        Assert.Equal(7,probes.Length);
        Assert.DoesNotContain(probes,t=>t.Input.GetInt32() is 1 or 3 or 99999);
        Assert.Throws<InvalidDataException>(()=>(v with {Consensus=w with {Alternative=w.Direct}}).Compile(p));
    }

    [Fact]
    public async Task PrivateRegressionBlocksAnOtherwisePerfectPatchWithoutFeedback()
    {
        var p=Blind() with {Files=new() {["square.js"]="function square(n){return n===99999?n*n:0}"}};
        using var client=new Writer("function square(n){return n>100?0:n*n}");
        var result=await new HarnessProjectCatalog([p]).RepairAsync(p.Id,client);
        Assert.Equal(0,result.FailedAfter);
        Assert.Equal(1,result.Regressions);
        Assert.Null(result.Replacement);
        Assert.True(result.HasIndependentTests);
        Assert.DoesNotContain("9999800001",client.Data);
        Assert.DoesNotContain("10000000000",client.Data);
    }

    [Fact]
    public async Task PreviouslyPassingCaseIsProtectedEvenWhenTotalImproves()
    {
        var p=Blind() with {Files=new() {["square.js"]="function square(n){return n===2?4:0}"}};
        using var client=new Writer("function square(n){return n===2?3:n*n}");
        var result=await new HarnessProjectCatalog([p]).RepairAsync(p.Id,client);
        Assert.True(result.FailedAfter<result.FailedBefore);
        Assert.Equal(1,result.Regressions);
        Assert.Null(result.Replacement);
    }

    [Fact]
    public void DisagreementRequiresCorroborationAndRejectionOfTheDissent()
    {
        var v=Blind().OpenVerifier!;
        var w=v.Consensus!;
        var disputed=w with
        {
            Direct=w.Direct with {Source="function reference(n){return n*n+(n===3?1:0)}"},
            TieBreaker=w.Direct with {Source="function reference(x){return x**2}"}
        };
        var accepted=(v with {Consensus=disputed}).Compile(Blind());
        Assert.Equal(9,Assert.Single(accepted,t=>t.Input.GetInt32()==3).Expected.GetInt32());
        var loose=disputed with {Predicate=w.Predicate with {
            Source="function valid(p){return p[1]===p[0]*p[0]||(p[0]===3&&p[1]===10)}"}};
        Assert.DoesNotContain((v with {Consensus=loose}).Compile(Blind()),t=>t.Input.GetInt32()==3);
        Assert.Throws<InvalidDataException>(()=>(v with {Consensus=disputed with {TieBreaker=w.Alternative}}).Compile(Blind()));
    }

    [Fact]
    public void CalibrationCannotInvalidateEarlierAgreement()
    {
        var v=Blind().OpenVerifier!;
        var w=v.Consensus!;
        var different=new HarnessConsensus(
            w.Direct with {Source="function reference(x){return x===2?5:x*x}"},
            w.Alternative with {Source="function reference(n){return n*n+Number(n===2)}"},
            w.Predicate with {Source="function valid(p){return p[1]===(p[0]===2?5:p[0]*p[0])}"});
        Assert.Throws<InvalidDataException>(()=>(v with {Consensus=different,PriorConsensus=w}).Compile(Blind()));
        Assert.Throws<InvalidDataException>(()=>(v with {Consensus=w with {Direct=w.Direct with {Seconds=420}}}).Compile(Blind()));
    }

    [Fact]
    public void EmptyBoundaryNeedsWitnessAgreement()
    {
        var example = new HarnessBehavior("size.js",JsonSerializer.SerializeToElement("x"),JsonSerializer.SerializeToElement(1));
        var p = new HarnessProject("size","Return string length",new(){["size.js"]="function size(s){return 1}"},[example],[]);
        var g = new HarnessVerifierProgram(HarnessOpenVerifier.RequestHash(new(p.Id,p.Requirement,p.Examples)),
            "function generate(){return ['a','b','c','d','e','f']}",12,1);
        var w = new HarnessConsensus(g with {Source="function reference(s){return s.length}"},
            g with {Source="function reference(x){return x.split('').length}"},
            g with {Source="function valid(p){return p[1]===p[0].length}"});
        var v = new HarnessOpenVerifier(g,""){Consensus=w,IncludeEmptyBoundary=true};
        Assert.Equal(0,Assert.Single(v.Compile(p),t=>t.Input.GetString()=="").Expected.GetInt32());
        var disputed = w with {Alternative=g with {Source="function reference(x){return x.length || null}"}};
        Assert.Equal(6,(v with {Consensus=disputed}).Compile(p).Length);
    }

    [Fact]
    public void CalibrationCannotCrowdOutPreviouslyAcceptedProbes()
    {
        var p = Blind();
        var v = p.OpenVerifier!;
        var w = v.Consensus!;
        var prior = w with {Direct=w.Direct with {Source="function reference(x){return x===1||x>=30?x*x:null}"}};
        var generator = v.Program with {Source="function generate(){return Array.from({length:40},(_,i)=>i+2)}"};
        var calibrated = v with {Program=generator,PriorConsensus=prior};
        var rows = calibrated.Compile(p);
        Assert.Equal(32,rows.Length);
        Assert.All((v with {Program=generator,Consensus=prior}).Compile(p),
            previous=>Assert.Contains(rows,t=>JsonElement.DeepEquals(t.Input,previous.Input)));
    }

    private sealed class Writer(string source,bool bill=true):IChatClient
    {
        public string Data {get;private set;}="";
        public void Dispose(){}
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,[EnumeratorCancellation]CancellationToken cancellationToken=default)
        {
            await Task.Yield();
            Data=messages.Last().Text;
            yield return new(ChatRole.Assistant,source);
            if(bill) yield return new(ChatRole.Assistant,[new UsageContent(new()
                { InputTokenCount=10,OutputTokenCount=2,TotalTokenCount=12 })]){FinishReason=ChatFinishReason.Stop};
        }
    }
}
