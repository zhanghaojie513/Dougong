using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class BoundaryChecksTests
{
    private static HarnessBehavior Probe(string module, object input, object expected, string? relation = null) =>
        new(module, JsonSerializer.SerializeToElement(input), JsonSerializer.SerializeToElement(expected)) { Relation = relation };

    private static HarnessProject Project() => new("codepoints", "Split into code points and join back.",
        new() { ["split.js"]="function split(s){return s.split('')}", ["join.js"]="function join(a){return a.join('')}" },
        [Probe("split.js","ab",new[]{"a","b"},"rename-symbol")],
        [Probe("split.js","😀",new[]{"😀"}), Probe("join.js",new[]{"private-value"},"private-value")]);

    [Fact]
    public void RenamingAvoidsCollisionsAndPreservesKeys()
    {
        var example = Probe("f.js",new {a="a𝄞"},new {a="a𠀀"},"rename-symbol");
        var derived = Assert.Single(HarnessBoundaryChecks.Generate([example]));
        Assert.Equal("🧭𝄞",derived.Input.GetProperty("a").GetString());
        Assert.Equal("🧭𠀀",derived.Expected.GetProperty("a").GetString());
        Assert.Empty(HarnessBoundaryChecks.Generate([example with {Relation=null}]));
        Assert.Throws<InvalidDataException>(() => HarnessBoundaryChecks.Generate([example with {Relation="guess"}]));
    }

    [Theory]
    [InlineData("permutation","[3,2,1]","[2,3,1]")]
    [InlineData("idempotent","[1,2,3,1,2,3]","[1,1,2,2,3,3]")]
    public void PublicRelationsPreserveExpectedValue(string relation,string first,string second)
    {
        var seed = Probe("f.js",new[]{1,2,3},42,relation);
        var checks = HarnessBoundaryChecks.Generate([seed]);
        Assert.Equal(new[]{first,second},checks.Select(c=>c.Input.GetRawText()));
        Assert.All(checks,c=>Assert.Equal(42,c.Expected.GetInt32()));
        Assert.Single(HarnessBoundaryChecks.Generate([Probe("f.js",new[]{1},1,"idempotent")]));
    }

    [Fact]
    public void ManifestBindsPublicRelationsAndRejectsPrivateOverlap()
    {
        var p = Project();
        var catalog = new HarnessProjectCatalog([p]);
        Assert.Equal(catalog.Digest,new HarnessProjectCatalog([p]).Digest);
        Assert.NotEqual(catalog.Digest,new HarnessProjectCatalog([p with {Examples=[p.Examples[0] with {Relation=null}]}]).Digest);
        var derived = HarnessBoundaryChecks.Generate(p.Examples)[0];
        foreach (var invalid in new[]{derived with {Relation=null},p.Tests[0] with {Relation="rename-symbol"}})
            Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([p with {Tests=[invalid,p.Tests[1]]}]));
    }

    [Fact]
    public async Task DerivedFailureIsCorrectedBeforeSealingWithoutDisclosingPrivateCases()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var p = Project();
            var catalog = new HarnessProjectCatalog([p]);
            using var model = new RepairClient();
            var service = await catalog.OpenAsync(root,"test",model,u=>new(u.TotalTokenCount,null,"PLAN"));
            var store = new HarnessBundleStore(Path.Combine(root,"store"));
            var bundle = await store.ReadAsync((await service.ActiveAsync())!.Version);
            var flow = new HarnessWorkflowPolicy("inspect_project","submit_project") { EditSequence=true };
            var revised = await store.ImportAsync(bundle with
            {
                Assets=[..bundle.Assets,new(HarnessAssetKind.Workflow,"flow",JsonSerializer.Serialize(flow))]
            });
            await store.ActivateAsync(revised,1,"test");
            var reply = await service.ServeAsync("test",catalog.Example(p.Id));
            Assert.True(reply.Evaluation.Passed);
            Assert.Equal(4,model.Step);
            Assert.Equal(40,reply.Evaluation.Metrics!.Usage.Tokens);
            var path = Path.Combine(root,"boundaries",reply.Evaluation.EvidenceId+".json");
            var evidence = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllBytesAsync(path));
            Assert.Equal(3,evidence.GetProperty("discovered").GetArrayLength());
            Assert.Equal(3,evidence.GetProperty("boundaryPassed").GetInt32());
            Assert.Equal(0,Assert.Single(evidence.GetProperty("correctedAttempts").EnumerateArray()).GetInt32());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }

    private sealed class RepairClient : IChatClient
    {
        public int Step;
        public void Dispose() { }
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default)=>Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                """{"comparison":"exact","requireJson":true,"requiredFields":[]}""")) { Usage=new(){TotalTokenCount=20} });
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,[EnumeratorCancellation] CancellationToken cancellationToken=default)
        {
            await Task.Yield();
            var n = Step++;
            var text = string.Join("\n",messages.Select(m=>m.Text));
            Assert.DoesNotContain("private-value",text);
            if (n==2) Assert.Contains("Derived public check failed",text);
            if (n==3) yield return new(ChatRole.Assistant,"ack");
            else
            {
                var args = new Dictionary<string,object?>();
                if (n>0)
                {
                    args["split"] = n==1 ? "function split(s){return s.split(\"\")}" : "function split(s){return Array.from(s)}";
                    args["join"] = "function join(a){return a.join(\"\")}";
                }
                yield return new(ChatRole.Assistant,[new FunctionCallContent("call-"+n,n==0?"inspect_project":"submit_project",args)]);
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant,[new UsageContent(new(){TotalTokenCount=10})])
                {FinishReason=n==3?ChatFinishReason.Stop:ChatFinishReason.ToolCalls};
        }
    }
}
