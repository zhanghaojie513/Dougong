using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class VerifierSynthesisTests
{
    static HarnessBehavior Point(int[] x, long y) => new("cost.js", JsonSerializer.SerializeToElement(x), JsonSerializer.SerializeToElement(y));
    static HarnessProject Case(Func<int[], long> target)
    {
        int[][] chains = [[6, -3, 11, -2, 1, -19, 5], [3, 2, -5, -24, 33, 0, -4]];
        return new("travel", "Calculate travel cost", new()
        {
            ["cost.js"] = "function cost(a){return a.length}",
            ["label.js"] = "function label(x){return 0}"
        }, chains.SelectMany(a => Enumerable.Range(1, a.Length).Select(i => Point(a[..i], target(a[..i])))).ToArray(),
        [Point([8, 1], target([8, 1])), Point([0], 0) with { Module = "label.js" }]);
    }

    [Fact]
    public void DiscoversCompoundProgramsWithNoDeclaredRelation()
    {
        var p = Case(a => a.Zip(a.Skip(1), (x, y) => Math.Abs(x - y)).Sum());
        var plan = HarnessVerifierSynthesis.Infer([p]);
        var law = Assert.Single(plan.Decisions);
        Assert.Equal(6, law.Generated);
        Assert.Equal(6, law.InitialFailures);
        Assert.Null(p.Examples[0].Relation);
        var code = law.Relation["append-v1:".Length..];
        Assert.Equal(24, HarnessVerifierSynthesis.Evaluate(code, 11, -4, 3, 9));
        var generated = HarnessBoundaryChecks.Generate(plan.Projects[0].Examples);
        foreach (var check in generated)
        {
            var xs = check.Input.EnumerateArray().Select(t => t.GetInt32()).ToArray();
            Assert.Equal(xs.Zip(xs.Skip(1), (a, b) => Math.Abs(a - b)).Sum(), check.Expected.GetInt32());
        }
        Assert.Equal(new HarnessProjectCatalog(plan.Projects).Digest, HarnessProjectCatalog.WithSynthesis([p]).Digest);
    }

    [Fact]
    public void IdenticalPublicInputsCanLeadToDifferentPrograms()
    {
        var sum = Case(a => a.Sum());
        var squares = Case(a => a.Sum(x => x * x));
        var first = Assert.Single(HarnessVerifierSynthesis.Infer([sum]).Decisions);
        var second = Assert.Single(HarnessVerifierSynthesis.Infer([squares]).Decisions);
        Assert.NotEqual(first.Relation, second.Relation);
        var changed = sum with { Tests = [Point([8, 1], -100), sum.Tests[1]] };
        Assert.Equal(first, Assert.Single(HarnessVerifierSynthesis.Infer([changed]).Decisions));
    }

    [Fact]
    public void RejectsContradictoryConfirmationOrInsufficientObservations()
    {
        var p = Case(a => a.Sum());
        p.Examples[^1] = p.Examples[^1] with { Expected = JsonSerializer.SerializeToElement(567) };
        Assert.Empty(HarnessVerifierSynthesis.Infer([p]).Decisions);
        Assert.Empty(HarnessVerifierSynthesis.Infer([p with { Examples = p.Examples[..7] }]).Decisions);
        Assert.Throws<OperationCanceledException>(() => HarnessVerifierSynthesis.Infer([p], new CancellationToken(true)));
    }

    [Fact]
    public void DerivedProbesCatchTruncationBeyondAllObservedPrefixLengths()
    {
        var task = Case(a => a.Sum());
        var files = new Dictionary<string, string>
        {
            ["cost.js"] = "function cost(a){return a.slice(0,7).reduce((s,x)=>s+x,0)}",
            ["label.js"] = "function label(a){return a[0]}"
        };
        var original = new HarnessProjectCatalog([task]);
        int observed = task.Examples.Length + task.Tests.Length;
        Assert.Equal(observed, original.CountPassed(task.Id,files));
        var extended = HarnessProjectCatalog.WithSynthesis([task],development:[]);
        Assert.Equal(observed, extended.CountPassed(task.Id,files));
        files["cost.js"] = "function cost(a){return a.reduce((s,x)=>s+x,0)}";
        Assert.Equal(observed + 6, extended.CountPassed(task.Id,files));
    }

    [Fact]
    public void RebuildRejectsForgedProgramAndAvoidsPrivateInputs()
    {
        var p = Case(a => a.Sum());
        var plan = HarnessVerifierSynthesis.Infer([p]);
        var rows = plan.Projects[0].Examples;
        var derived = HarnessBoundaryChecks.Generate(rows)[0] with { Relation = null };
        Assert.Empty(HarnessVerifierSynthesis.Infer([p with { Tests = [derived, p.Tests[1]] }]).Decisions);
        rows[0] = rows[0] with { Relation = "append-v1:p x *" };
        Assert.Throws<InvalidDataException>(() => new HarnessProjectCatalog(plan.Projects));
    }

    [Fact]
    public void SignedExtremesAreNeededToDifferentiateMagnitudeAndMaximum()
    {
        var p = Case(a => a.Max());
        int[] weak = [3, 2, -5, 8, -1, 4, -4];
        for (int i = 1; i <= 7; i++) p.Examples[6 + i] = Point(weak[..i], weak[..i].Max());
        Assert.Empty(HarnessVerifierSynthesis.Infer([p]).Decisions);
    }

    [Theory]
    [InlineData("p x eval")]
    [InlineData("p n x")]
    [InlineData("p +")]
    [InlineData("p x + 1 + 1 +")]
    public void InterpreterRejectsInvalidOrUnboundedInstructions(string code)
    {
        Assert.Throws<InvalidDataException>(() => HarnessVerifierSynthesis.Evaluate(code, 1, 2, 3, 4));
        Assert.Throws<OverflowException>(() => HarnessVerifierSynthesis.Evaluate("p x *", 9007199254740991, 2, 3, 4));
    }
}
