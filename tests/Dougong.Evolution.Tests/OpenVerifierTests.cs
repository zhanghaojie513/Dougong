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
