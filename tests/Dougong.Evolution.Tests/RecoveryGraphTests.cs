using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class RecoveryGraphTests
{
    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);
    private static HarnessBehavior Row(string module, object x, string expected) => new(module + ".js", J(x), J(expected));
    private static HarnessBehavior Signal(string signals, string state) =>
        Row("scan", signals.Select(c => c.ToString()).ToArray(), state);

    private static HarnessProject TaskCase() => new("upload", "Retry incomplete uploads. Report the first final outcome.",
        new()
        {
            ["scan.js"] = "function scan(xs){return xs[0]==='w'?'busy':'sent'}",
            ["route.js"] = "function route(s){return s==='busy'?'later':'now'}",
            ["park.js"] = "function park(s){return s==='later'?'wait':'invalid'}",
            ["finish.js"] = "function finish(s){return s==='now'?'done':'invalid'}"
        },
        [Signal("w","busy"),Signal("y","sent"),Signal("ww","busy"),Signal("wy","sent"),
         Signal("wwy","sent"), Row("route","busy","later"),Row("route","sent","now"),
         Row("park","later","wait"),Row("finish","now","done")],
        [Signal("wwwwwwy", "sent"), Row("route", "bad", "invalid"), Row("park", "bad", "invalid"), Row("finish", "bad", "invalid")]);

    [Fact]
    public void RecoversLoopsBranchesAndSeparatesPropagationFromIndependentFailures()
    {
        var task = TaskCase();
        var graph = HarnessRecoveryGraph.Learn(task.Examples)!;
        var sequence = Signal("wwwy", "sent").Input;
        Assert.Equal(new[] { "scan.js", "route.js", "finish.js" }, graph.Trace(sequence).Select(r => r.Module));
        Assert.Equal("park.js", graph.Trace(Signal("wwww", "busy").Input)[^1].Module);
        var diagnosis = graph.Diagnose(task, sequence);
        Assert.All(diagnosis, d => Assert.False(d.PrefixPassed));
        Assert.Equal(new[] { false, true, true }, diagnosis.Select(d => d.IsolatedPassed));
        task.Files["finish.js"] = "function finish(s){return 'bad'}";
        Assert.Equal(new[] { false, true, false }, graph.Diagnose(task, sequence).Select(d => d.IsolatedPassed));
        task.Files["scan.js"] = "function scan(xs){return xs.includes('y')?'sent':'busy'}";
        task.Files["finish.js"] = "function finish(s){return s==='now'?'done':'invalid'}";
        Assert.All(graph.Diagnose(task, sequence), d => Assert.True(d.PrefixPassed && d.IsolatedPassed));
    }

    [Fact]
    public void NoGuessingForUnknownTransitionAmbiguousDispatchCycleOrContradiction()
    {
        var rows = TaskCase().Examples;
        var graph = HarnessRecoveryGraph.Learn(rows)!;
        Assert.Empty(graph.Trace(Signal("yy", "").Input));
        Assert.Empty(graph.Trace(Signal(new string('w', 65), "").Input));
        Assert.Null(HarnessRecoveryGraph.Learn([.. rows, Row("other", "busy", "later")]));
        Assert.Null(HarnessRecoveryGraph.Learn(rows.Where(r => r != rows[4])));
        rows[4] = Signal("wwy", "busy");
        Assert.Null(HarnessRecoveryGraph.Learn(rows));
        rows = TaskCase().Examples;
        rows[^1] = Row("finish", "now", "busy");
        Assert.Null(HarnessRecoveryGraph.Learn(rows));
    }

    [Fact]
    public void ReconstructsFrozenGraphAndDoesNotTrainOnHiddenLabels()
    {
        var task = TaskCase();
        var plan = HarnessRecoveryGraph.Infer([task]);
        var choice = Assert.Single(plan.Decisions);
        Assert.Equal(12, choice.Generated);
        Assert.Equal(6, choice.InitialFailures);
        var frozen = plan.Projects.Single().Examples;
        Assert.Equal(12, HarnessBoundaryChecks.Generate(frozen).Count);
        task.Tests[0] = Signal("wwwwwwy", "other");
        Assert.Equal(choice, Assert.Single(HarnessRecoveryGraph.Infer([task]).Decisions));
        task.Tests[0] = Signal("wwwy", "sent");
        Assert.Empty(HarnessRecoveryGraph.Infer([task]).Decisions);
        frozen[0] = frozen[0] with { Relation = choice.Relation + "altered" };
        Assert.Throws<InvalidDataException>(() => HarnessBoundaryChecks.Generate(frozen));
    }

    private static HarnessRunTrace Trace(int n, bool retry)
    {
        var calls = new List<HarnessToolTrace> { new("read", "1", ToolCallOutcome.Succeeded, new string('A', 64)) };
        if (retry) calls.Add(new("write", "2", ToolCallOutcome.Succeeded, new string('B', 64)));
        var hash = n.ToString("X64");
        calls.Add(new("write", "3", ToolCallOutcome.Succeeded, hash));
        return new(calls.Count + 1, calls, hash, hash, AgentRunOutcome.Completed, null);
    }

    private static HarnessTaskEvaluation Grade(int n, bool retry)
    {
        string id = Guid.NewGuid().ToString("N");
        var trace = Trace(n, retry);
        return new(true, true, [new("source", true, id)], null, "", id)
        { ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace, rejectedEdits = retry ? 1 : 0 }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
    }

    [Fact]
    public void RecoveryRequiresSeparateSuccessfulBranchesAndNoRepeatedCommit()
    {
        var rows = Enumerable.Range(1, 6).Select(n => Grade(n, n > 3)).ToArray();
        Assert.Null(HarnessToolRecovery.Learn(rows.Take(5)));
        Assert.Null(HarnessToolRecovery.Learn([.. rows, Grade(3, true)]));
        var model = HarnessToolRecovery.Learn(rows)!;
        var trace = Trace(10, true);
        Assert.Equal("recovered", model.Diagnose(trace, 1, trace.OutputHash).Stage);
        Assert.False(model.Diagnose(trace, 0, trace.OutputHash).MayDeliver);
        Assert.False(model.Diagnose(trace, 2, trace.OutputHash).MayDeliver);
        Assert.False(model.Diagnose(trace, 1, null).MayDeliver);
        var duplicate = trace with { Calls = [trace.Calls[0], trace.Calls[2] with { InvocationId = "2" }, trace.Calls[2]] };
        Assert.False(model.Diagnose(duplicate, 1, trace.OutputHash).MayDeliver);
        Assert.Equal("delivery", model.Diagnose(trace with { OutputHash = new string('C', 64) }, 1, trace.OutputHash).Stage);
    }

    [Fact]
    public void CompleteTableCompilesWithoutHiddenLabelsAndPartialRowsRemainHypotheses()
    {
        var task = TaskCase();
        var partial = HarnessRecoveryGraph.Learn(task.Examples)!;
        Assert.Null(partial.Draft(task));
        Assert.Null(partial.Propose(task));
        var hypothesis = task with { Examples = [.. task.Examples, Signal("yw", "sent")] };
        var model = HarnessRecoveryGraph.Learn(hypothesis.Examples)!;
        var patch = model.Propose(hypothesis)!;
        Assert.Null(model.Draft(hypothesis));
        Assert.Empty(model.Trace(Signal("yy", "").Input));
        var complete = hypothesis with { Examples = [.. hypothesis.Examples, Signal("yy", "sent")] };
        var full = HarnessRecoveryGraph.Learn(complete.Examples)!;
        var compiled = full.Draft(complete)!;
        Assert.Equal(patch, compiled);
        Assert.Equal(compiled, full.Draft(complete with { Tests = [] }));
        var fixedTask = complete with { Files = new Dictionary<string, string>(compiled) };
        Assert.All(full.Diagnose(fixedTask, Signal("wwwy", "").Input), d => Assert.True(d.PrefixPassed && d.IsolatedPassed));
        Assert.Null(full.Draft(hypothesis));
    }

    [Fact]
    public void DeliveryRestorationRequiresAuthorizedReceiptAndEveryNonDeliveryCheck()
    {
        var model = HarnessToolRecovery.Learn(Enumerable.Range(1, 6).Select(n => Grade(n, n > 3)))!;
        var grade = Grade(10, true);
        var original = Trace(10, true);
        const string receipt = "{\"ok\":true}";
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(receipt)));
        var trace = original with { Calls = [original.Calls[0], original.Calls[1], original.Calls[2] with { ContentHash = sha }] };
        var score = grade with
        {
            Passed = false,
            Checks = new[] { "reference", "source", "behavior", "tool-data", "tool-path", "boundary" }
            .Select(k => new HarnessCheckResult(k, k != "reference", grade.EvidenceId)).ToArray(),
            ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace, rejectedEdits = 1 }, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
        Assert.Equal(receipt, model.RecoverReceipt(score, receipt));
        Assert.Null(model.RecoverReceipt(score, receipt + " "));
        Assert.Null(model.RecoverReceipt(score with { Completed = false }, receipt));
        Assert.Null(model.RecoverReceipt(score with { Checks = score.Checks.SkipLast(1).ToArray() }, receipt));
        Assert.Null(model.RecoverReceipt(score with { Checks = [.. score.Checks, new("extra", false, grade.EvidenceId)] }, receipt));
    }
}
