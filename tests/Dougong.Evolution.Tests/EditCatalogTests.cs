using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class EditCatalogTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root,true); }
    private const string After = "// adjacent context\r\n    List<string> names = [];\r\n// end\r\n";
    private static HarnessEditCase Case() => new("Example.cs",2,"Use a collection expression.",
        After.Replace("List<string> names = []","var names = new List<string>()"),
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(After)))) {ReviewLine="    List<string> names = [];"};

    [Fact]
    public void RejectsDriftOverlapAndInvalidInput()
    {
        var item=Case();
        Assert.Throws<InvalidDataException>(()=>new HarnessEditCatalog([item,item with {File="other"}]));
        Assert.Throws<InvalidDataException>(()=>new HarnessEditCatalog([item with {ReviewLine="unexpected"}]));
        Assert.Throws<InvalidDataException>(()=>new HarnessEditCatalog([item with {Line=0}]));
        Assert.Throws<InvalidDataException>(()=>new HarnessEditCatalog([item with {Source=After}]));
    }

    private sealed class SimulatedClient(bool recover):IChatClient
    {
        public int Requests;
        public void Dispose() { }
        public object? GetService(Type type,object? key=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)
            => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                """{"comparison":"exact","requireJson":true,"requiredFields":[]}""")){Usage=new(){TotalTokenCount=20}});
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,[EnumeratorCancellation] CancellationToken cancellationToken=default)
        {
            await Task.Yield();
            var n=Requests++;
            var names=options.ReadToolDeclarations().Select(x=>x.Id).ToArray();
            Assert.Equal(n==0?["inspect_line"]:n<=2?["stage_edit"]:Array.Empty<string>(),names);
            var context=string.Join("\n",messages.Select(m=>m.Text));
            Assert.DoesNotContain("adjacent context",context);
            if (n==1) Assert.Contains("names",context);
            if (n==2) Assert.Contains("no changes",context);
            if (n==3)
            {
                if (recover) Assert.Contains("Host captured",context);
                yield return new(ChatRole.Assistant,"ack");
            }
            else
            {
                var args=new Dictionary<string,object?>();
                if (n>0) args["replacement"]=n==2 && recover ? "List<string> names = [];" : "List<string> wrong = [];";
                yield return new(ChatRole.Assistant,[new FunctionCallContent("call-"+n,names.Single(),args)]);
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant,[new UsageContent(new(){TotalTokenCount=10})])
                {FinishReason=n==3?ChatFinishReason.Stop:ChatFinishReason.ToolCalls};
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectsToolsFocusesContextAndRetriesOnlyUnchangedEdits(bool recover)
    {
        var catalog=new HarnessEditCatalog([Case()]);
        using var model=new SimulatedClient(recover);
        var service=await catalog.OpenAsync(root,"config",model,u=>new(u.TotalTokenCount,null,"PLAN"));
        var store=new HarnessBundleStore(Path.Combine(root,"store"));
        var initial=(await service.ActiveAsync())!;
        var bundle=await store.ReadAsync(initial.Version);
        var workflow=new HarnessWorkflowPolicy("inspect_line","stage_edit"){EditSequence=true};
        var version=await store.ImportAsync(bundle with {Assets=[..bundle.Assets,
            new(HarnessAssetKind.Workflow,"flow",JsonSerializer.Serialize(workflow))]});
        await store.ActivateAsync(version,1,"fixture");
        var item=catalog.Example("Example.cs");
        Assert.DoesNotContain("List<string>",item.Prompt);
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.ServeAsync("tamper",item with {Reference="{}"}));
        var reply=await service.ServeAsync("session",item);
        Assert.Equal(recover,reply.Evaluation.Passed);
        Assert.Equal(4,model.Requests);
        Assert.Equal(40,reply.Evaluation.Metrics!.Usage.Tokens);
        Assert.Equal(recover?1:2,reply.Evaluation.ExecutionEvidence!.Value.GetProperty("rejectedEdits").GetInt32());
        var file=Path.Combine(root,"patches",reply.Evaluation.EvidenceId+".cs");
        Assert.Equal(recover,File.Exists(file));
        if (recover)
        {
            Assert.Equal(After,File.ReadAllText(file));
            Assert.Equal(item.Reference,reply.Output);
        }
    }
}
