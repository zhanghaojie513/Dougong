using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class JsonFeedbackTests
{
    [Theory]
    [InlineData("```json\n[1,2]\n```", "[1,2]")]
    [InlineData("```JSON\r\n{ \"x\" : 1 }\r\n```", "{ \"x\" : 1 }")]
    [InlineData("text\n```json\n[]\n```", null)]
    [InlineData("```json\n[]\n```\nextras", null)]
    [InlineData("```json\n{\"a\":1,\"a\":2}\n```", null)]
    [InlineData("```json\nfalse\n```", null)]
    [InlineData("```json\n[2\n```", null)]
    [InlineData("```\n[]\n```\n```\n[]\n```", null)]
    [InlineData("[]", null)]
    public void OnlyOneCompleteContainer(string text, string? expected)
        => Assert.Equal(expected,HarnessJsonTasks.Unwrap(text));

    [Fact]
    public void RegistrationRequiresUnambiguousInput()
    {
        const string header = "请将以下键值对转成对象，所有值保留为字符串，只输出 JSON 对象。\n";
        Assert.Null(HarnessJsonTasks.Recognize(header+"a=1\na=2"));
        Assert.Null(HarnessJsonTasks.Recognize("summarize\na\nb"));
        var item = HarnessJsonTasks.Recognize(header+"a=001\nb=X=Y")!;
        Assert.Equal(item.Key,HarnessJsonTasks.Recognize(header+"b=X=Y\na=001")!.Key);
        Assert.Equal("001",JsonSerializer.Deserialize<Dictionary<string,string>>(item.Reference)!["a"]);
    }

    [Fact]
    public void SuccessCannotSupplyFailureEvidence()
    {
        var dev = new HarnessDevelopmentObservation("task","request","",[],"e",true,null)
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new {verifiedJsonFence=true}) };
        var request = new HarnessOptimizationRequest(HarnessJsonTasks.Options("test","config").Baseline,[dev]);
        Assert.DoesNotContain(HarnessTraceDiagnosis.Analyze(request),x=>x.Signal=="verified-json-fence");
        Assert.Contains(HarnessTraceDiagnosis.Analyze(request with { Observations=[dev with {Passed=false}] }),
            x=>x.Signal=="verified-json-fence");
    }

    [Fact]
    public async Task WorkflowCannotRunWithToolsOrWithoutJsonChecks()
    {
        var root = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HarnessBundleStore(root);
            foreach (var bundle in new[]{ HarnessBundleTests.Bundle("a",["reference"]),
                HarnessBundleTests.Bundle("b",["json"],tools:["read"]) })
            {
                await Assert.ThrowsAsync<InvalidDataException>(()=>store.ImportAsync(bundle with
                { Assets=[..bundle.Assets,new(HarnessAssetKind.Workflow,"flow","{\"unwrapJsonFence\":true}")] }));
            }
        }
        finally { OwnedTestDirectory.Delete(root); }
    }
}
