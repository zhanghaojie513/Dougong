using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class RelationInferenceTests
{
    static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static HarnessBehavior Sample(object input, object expected) => new("reduce.js", J(input), J(expected));
    static HarnessProject Numbers() => new("sales", "Return sum of integer amounts.",
        new() { ["reduce.js"] = "function reduce(a){return a.reduce((s,x)=>s+x,0)}", ["next.js"] = "function next(x){return 0}" },
        [Sample(new[] { 1, 3, 4, 2 }, 10), Sample(new[] { 3, 1, 4, 2 }, 10)],
        [Sample(new[] { 1, 1 }, 2), new("next.js", J(0), J(0))]);

    [Fact]
    public void InferenceUsesPublicEvidenceAndPreservesInputs()
    {
        var task = Numbers();
        var inferred = HarnessRelationInference.Infer([task], []);
        Assert.Equal("permutation", Assert.Single(inferred.Decisions).Relation);
        Assert.Equal(2, HarnessBoundaryChecks.Generate(inferred.Projects[0].Examples).Count);
        Assert.Null(task.Examples[0].Relation);
        task.Files.Clear();
        Assert.Equal(2, inferred.Projects[0].Files.Count);
    }

    [Fact]
    public void ConflictsEvenOutsideTheSeedAndOrderSensitiveGoalsAbstain()
    {
        var p = Numbers();
        var conflict = p with { Examples = [.. p.Examples, Sample(new[] { 4, 5 }, 9), Sample(new[] { 5, 4 }, 8)] };
        Assert.Empty(HarnessRelationInference.Infer([conflict], []).Decisions);
        Assert.Empty(HarnessRelationInference.Infer([p with { Requirement = "Return sum of first two items." }], []).Decisions);
        Assert.Empty(HarnessRelationInference.Infer([p with { Examples = [p.Examples[0]] }], []).Decisions);
        Assert.Throws<OperationCanceledException>(() => HarnessRelationInference.Infer([p], [], new CancellationToken(true)));
    }

    [Fact]
    public void NoPrivateWitnessOrLeakage()
    {
        var p = Numbers();
        var noWitness = p with { Examples = [p.Examples[0]], Tests = [.. p.Tests, p.Examples[1]] };
        Assert.Empty(HarnessRelationInference.Infer([noWitness], []).Decisions);
        var overlap = p with { Tests = [.. p.Tests, Sample(new[] { 2, 4, 3, 1 }, 10), Sample(new[] { 2, 4, 1, 3 }, 10)] };
        Assert.Empty(HarnessRelationInference.Infer([overlap], []).Decisions);
        var changed = p with { Tests = [p.Tests[0] with { Expected = J(-1) }, p.Tests[1]] };
        Assert.Equal(HarnessRelationInference.Infer([p], []).Decisions, HarnessRelationInference.Infer([changed], []).Decisions);
    }

    static HarnessRelationHistory History()
    {
        var eid = Guid.NewGuid().ToString("N");
        var files = new Dictionary<string, string> { { "reduce.js", "function reduce(x){return x.length}" }, { "n.js", "function n(x){return x}" } };
        var before = files.ToDictionary(k => k.Key, k => Hash("before:" + k.Key));
        var receipt = JsonSerializer.Serialize(new
        {
            project = "old",
            changes = files.Select(f => new
            { file = f.Key, before = before[f.Key], after = Hash(f.Value), source = f.Value })
        });
        var trace = new HarnessRunTrace(3, [new("inspect_project","1",ToolCallOutcome.Succeeded,Hash("inspect")),
            new("submit_project","2",ToolCallOutcome.Succeeded,Hash(receipt))], Hash(receipt), Hash(receipt), AgentRunOutcome.Completed, null);
        return new("old", "Count Unicode code points", Sample("abc", 3), files, before,
            new(true, false, [new("behavior", false, eid), new("source", true, eid)], null, "", eid)
            { ExecutionEvidence = J(new { projectTask = true, trace }) });
    }

    [Fact]
    public void RequiresReproducedFailureAndValidTraceBeforeTransfer()
    {
        var task = Numbers() with
        {
            Requirement = "Return array of Unicode code points.",
            Examples = [Sample("ab", new[] { "a", "b" }), Sample("xb", new[] { "x", "b" })]
        };
        task.Files["reduce.js"] = "function reduce(s){return s.split('')}";
        var history = History();
        Assert.Empty(HarnessRelationInference.Infer([task], []).Decisions);
        var decision = Assert.Single(HarnessRelationInference.Infer([task], [history]).Decisions);
        Assert.Equal(3, decision.InitialFailures);
        Assert.Equal(history.Evaluation.EvidenceId, decision.EvidenceId);
        Assert.Empty(HarnessRelationInference.Infer([task], [history with { Seed = Sample("abc", 5) }]).Decisions);
        Assert.Empty(HarnessRelationInference.Infer([task], [history with { Evaluation = history.Evaluation with { ExecutionEvidence = null } }]).Decisions);
        Assert.Throws<InvalidDataException>(() => HarnessRelationInference.Infer([task with { Id = "old" }], [history]));
        history.Submission["reduce.js"] += " ";
        Assert.Empty(HarnessRelationInference.Infer([task], [history]).Decisions);
    }

    [Fact]
    public void OnePublicSeedNeedsBothControlsAndARealMismatch()
    {
        var p = Numbers() with { Requirement = "Split into Unicode code points.", Examples = [Sample("ab", new[] { "a", "b" })] };
        p.Files["reduce.js"] = "function reduce(s){return s.split('')}";
        var one = Assert.Single(HarnessRelationInference.Infer([p], [History()]).Decisions);
        Assert.Null(one.Witness);
        Assert.Equal(3, one.InitialFailures);
        p.Files["reduce.js"] = "function reduce(s){return ['a','b']}";
        Assert.Empty(HarnessRelationInference.Infer([p], [History()]).Decisions);
        p.Files["reduce.js"] = "function reduce(s){return Array.from(s)}";
        Assert.Empty(HarnessRelationInference.Infer([p], [History()]).Decisions);
    }

    [Fact]
    public void IdempotenceRequiresRepetitionEvidence()
    {
        var p = Numbers() with
        {
            Requirement = "Return distinct item IDs.",
            Examples = [Sample(new[] { 1, 2, 2, 3 }, new[] { 1, 2, 3 }), Sample(new[] { 1, 1, 2, 3 }, new[] { 1, 2, 3 })]
        };
        p.Files["reduce.js"] = "function reduce(x){return Array.from(new Set(x))}";
        Assert.Equal("idempotent", Assert.Single(HarnessRelationInference.Infer([p], []).Decisions).Relation);
        Assert.Empty(HarnessRelationInference.Infer([p with { Requirement = "Return distinct frequency counts." }], []).Decisions);
    }
}
