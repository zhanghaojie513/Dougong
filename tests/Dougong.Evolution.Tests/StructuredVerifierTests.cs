using Dougong.Agent;
using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class StructuredVerifierTests
{
    private static JsonElement J(object x) => JsonSerializer.SerializeToElement(x);
    private static HarnessBehavior E(object x, object y) => new("process.js", J(x), J(y));
    private static HarnessBehavior Edge(string state, string events, string result) =>
        E(new { state, events = events.Select(c => c.ToString()).ToArray() }, result);
    private static HarnessBehavior[] StateExamples() => [
        Edge("off","a","on"),Edge("off","b","off"),Edge("on","a","off"),Edge("on","b","on"),
        Edge("off","ab","on"),Edge("on","aa","on")];

    [Fact]
    public void StringsComposeByRuneWithoutCascadingReplacements()
    {
        HarnessBehavior[] samples = [E("🐱", "!"), E("!", "!!"), E("🐱!", "!!!"), E("!!", "!!!!")];
        var rule = HarnessStructuredVerifier.Learn(samples)!;
        Assert.Equal("text", rule.Kind);
        Assert.Equal("!!!!", rule.Evaluate(J("🐱!🐱"))!.Value.GetString());
        Assert.Null(rule.Evaluate(J("other")));
        Assert.Null(HarnessStructuredVerifier.Learn([.. samples, E("!🐱", "wrong")]));
        Assert.Null(HarnessStructuredVerifier.Learn(samples.Take(2)));
    }

    [Theory]
    [InlineData("max", 9, 8, 7)]
    [InlineData("min", 1, 2, 4)]
    [InlineData("first", 1, 8, 4)]
    [InlineData("last", 9, 2, 7)]
    public void LearnGroupingAndCheckOrdinaryNames(string op, int a, int b, int expected)
    {
        static object[] Items(string id, int x, int y) => [new { id, n = x }, new { id, n = y }];
        var rule = HarnessStructuredVerifier.Learn([E(Items("aa",1,9),new{aa=a}),E(Items("bb",8,2),new{bb=b}),
            E(new[]{new{id="cc",n=0}},new{cc=0})])!;
        Assert.Equal(op, rule.Program.GetProperty("op").GetString());
        Assert.Equal(expected, rule.Evaluate(J(Items("toString", 4, 7)))!.Value.GetProperty("toString").GetInt32());
        Assert.Null(rule.Evaluate(J(new[] { new { n = 4 } })));
    }

    [Fact]
    public void AmbiguousAggregationAbstains()
    {
        var xs = new[] { new { key = "a", id = 1 }, new { key = "a", id = 3 } };
        Assert.Null(HarnessStructuredVerifier.Learn([E(xs,new{a=3}),
            E(xs.Select(x=>new{key="b",x.id}),new{b=3}),E(new[]{xs[0]},new{a=1})]));
    }

    [Fact]
    public void CompiledTransitionsReplayLongPathsAndRejectUnknownEvents()
    {
        var examples = StateExamples();
        var rule = HarnessStructuredVerifier.Learn(examples)!;
        Assert.Equal("on", rule.Evaluate(Edge("off", "ababab", "").Input)!.Value.GetString());
        Assert.Null(rule.Evaluate(Edge("off", "c", "").Input));
        Assert.Null(rule.Evaluate(Edge("off", new string('a', 65), "").Input));
        Assert.Null(HarnessStructuredVerifier.Learn([.. examples, Edge("off", "aaa", "off")]));
    }

    [Fact]
    public void CounterexamplesReproduceWithoutPrivateLabelsOrCandidateCode()
    {
        var task = new HarnessProject("toggle", "Replay toggles",
            new() { ["process.js"] = "function process(x){return x.state}", ["finish.js"] = "function finish(x){return x}" },
            StateExamples(), [Edge("on", "aaaa", "on"), new("finish.js", J("a"), J("a"))]);
        var plan = HarnessVerifierSynthesis.Infer([task]);
        var decision = Assert.Single(plan.Decisions);
        Assert.True(decision.InitialFailures > 0);
        var rows = plan.Projects[0].Examples;
        var checks = HarnessBoundaryChecks.Generate(rows);
        Assert.Equal(6, checks.Count);
        var other = task with { Tests = [task.Tests[0] with { Expected = J("changed") }, task.Tests[1]] };
        Assert.Equal(decision, HarnessVerifierSynthesis.Infer([other]).Decisions.Single());
        Assert.Empty(HarnessVerifierSynthesis.Infer([task with { Tests = [checks[0] with { Relation = null }, task.Tests[1]] }]).Decisions);
        rows[0] = rows[0] with { Relation = decision.Relation + "bad" };
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog(plan.Projects));
    }

    private static HarnessToolTrace Call(string tool, string id, char hash) =>
        new(tool, id, ToolCallOutcome.Succeeded, new string(hash, 64));
    private static HarnessRunTrace Trace(char hash) => new(4,
        [Call("lookup", "a", 'A'), Call("calculate", "b", 'B'), Call("publish", "c", hash)],
        new string(hash, 64), new string(hash, 64), AgentRunOutcome.Completed, null);
    private static HarnessTaskEvaluation Passed(char hash)
    {
        string eid = Guid.NewGuid().ToString("N");
        return new(true, true, [new("source", true, eid)], null, "", eid) { ExecutionEvidence = J(new { trace = Trace(hash) }) };
    }

    [Fact]
    public void ToolPathsRequireOrderedDistinctCompletedInvocationsAndMatchedReceipt()
    {
        var rule = HarnessToolVerifier.Learn([Passed('C'), Passed('D'), Passed('E')])!;
        var t = Trace('F');
        var calls = t.Calls;
        Assert.True(rule.Verify(t, t.OutputHash));
        Assert.False(rule.Verify(t, new string('0', 64)));
        Assert.False(rule.Verify(t with { Calls = [calls[0], calls[2]] }, t.OutputHash));
        Assert.False(rule.Verify(t with { Calls = [calls[1], calls[0], calls[2]] }, t.OutputHash));
        Assert.False(rule.Verify(t with { Calls = [calls[0], calls[1] with { InvocationId = "a" }, calls[2]] }, t.OutputHash));
        var retry = t with { Calls = [calls[0], calls[1], Call("publish", "r", 'A'), calls[2]] };
        Assert.True(rule.Verify(retry, t.OutputHash, 1));
        Assert.False(rule.Verify(retry, t.OutputHash));
        Assert.False(rule.Verify(retry, t.OutputHash, 2));
        Assert.False(rule.Verify(retry with { Calls = [calls[0], calls[1], Call("publish", "r", 'F'), calls[2]] }, t.OutputHash, 1));
    }

    [Fact]
    public void ToolProtocolCannotLearnFromReplayedOrInconsistentSuccess()
    {
        var a = Passed('A');
        Assert.Null(HarnessToolVerifier.Learn([a, a, a]));
        Assert.Null(HarnessToolVerifier.Learn([a, Passed('B'), Passed('C') with { Passed = false }]));
        Assert.Null(HarnessToolVerifier.Learn([a, Passed('B'), Passed('C') with { ExecutionEvidence = J(new { trace = "bad" }) }]));
        Assert.Null(HarnessToolVerifier.Learn([a,Passed('B'),Passed('C') with {ExecutionEvidence=J(new{trace=Trace('C') with
            {Calls=[Call("lookup","a",'A'),Call("publish","c",'C')]}})}]));
    }
}
