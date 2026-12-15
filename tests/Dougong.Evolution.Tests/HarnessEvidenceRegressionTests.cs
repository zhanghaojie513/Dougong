using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class HarnessEvidenceRegressionTests
{
    [Theory]
    [InlineData("{\"trace\":{}}")]
    [InlineData("{\"trace\":{\"calls\":[null]}}")]
    [InlineData("{\"trace\":42}")]
    [InlineData("{\"trace\":{\"calls\":null}}")]
    public void PartialTraceKeepsVerifiedHostFailure(string json)
    {
        var item=new HarnessDevelopmentObservation("task","query","failed",[new("schema",false,"id")],"id",false,null)
            { ExecutionEvidence=JsonSerializer.Deserialize<JsonElement>(json) };
        var finding=Assert.Single(HarnessTraceDiagnosis.Analyze(new(HarnessBundleTests.Bundle("app"),[item])));
        Assert.Equal("failed-contract",finding.Signal);
        Assert.Equal(["schema"],finding.FailedChecks);
    }

    [Fact]
    public void DefaultSerializerPreservesToolEvidence()
    {
        var trace=new HarnessRunTrace(1,[new("read","id",ToolCallOutcome.Failed,null)],"","",AgentRunOutcome.Completed,null);
        var item=new HarnessDevelopmentObservation("task","query","failed",[new("schema",false,"id")],"id",false,null)
            { ExecutionEvidence=JsonSerializer.SerializeToElement(new {Trace=trace}) };
        var finding=Assert.Single(HarnessTraceDiagnosis.Analyze(new(HarnessBundleTests.Bundle("app"),[item])));
        Assert.Equal("tool-failure",finding.Signal);
        Assert.Equal("read",finding.ToolId);
    }
}
