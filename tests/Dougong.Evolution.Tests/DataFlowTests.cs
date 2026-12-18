using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class DataFlowTests
{
    static HarnessBehavior E(string module, object x, object y) =>
        new(module+".js",JsonSerializer.SerializeToElement(x),JsonSerializer.SerializeToElement(y));

    private static HarnessProject Text() => new("labels","Encode and measure.",
        new() { ["encode.js"]="function encode(x){return x.replaceAll('|','%7C')}",
            ["measure.js"]="function measure(x){return x.length}" },
        [E("encode","|","%7C"),E("encode","🐝","🐝"),E("encode","e","e"),E("encode","\u0301","\u0301"),
         E("encode","e\u0301","e\u0301"),E("encode","|e","%7Ce"),E("measure","%7C",3),
         E("measure","🐝",1),E("measure","e\u0301",2)],
        [E("encode","long","long"),E("measure","x",1)]);

    [Fact]
    public void FindsAnUnwiredJoinAndDiscriminatesScalarsFromUtf16AndGraphemes()
    {
        var p = Text();
        var plan = HarnessDataFlow.Infer([p]);
        var decision = Assert.Single(plan.Decisions,x=>x.Module=="measure.js");
        Assert.Equal("flow-v1:observed-runes",decision.Relation);
        Assert.True(decision.InitialFailures > 0);
        Assert.DoesNotContain(p.Examples,x=>x.Via!=null);
        var probes = HarnessBoundaryChecks.Generate(plan.Projects.Single().Examples);
        Assert.Contains(probes,x=>x.Module=="measure.js" && x.Via is ["encode.js"]);
        var changed = p with { Tests = [p.Tests[0], E("measure","x",42)] };
        Assert.Equal(plan.Decisions,HarnessDataFlow.Infer([changed]).Decisions);
    }

    [Fact]
    public void MissingWitnessOrAmbiguousProducerCannotCreateAWire()
    {
        var p = Text();
        var few = p with { Examples = p.Examples[..^1] };
        Assert.DoesNotContain(HarnessDataFlow.Infer([few]).Projects.Single().Examples,e=>e.Via!=null);
        p.Files.Add("copy.js","function copy(x){return x}");
        var both = p with { Examples = [..p.Examples,E("copy",1,"%7C"),E("copy",2,"🐝"),E("copy",3,"e\u0301")],
            Tests = [..p.Tests,E("copy",4,4)] };
        Assert.DoesNotContain(HarnessDataFlow.Infer([both]).Projects.Single().Examples,e=>e.Via!=null);
    }

    [Fact]
    public void RejectsConflictingConsumerAndContractDrift()
    {
        var p = Text();
        var plan = HarnessDataFlow.Infer([p]);
        var frozen = plan.Projects.Single();
        var seed = frozen.Examples[^1];
        frozen.Examples[^1] = seed with { Relation = "flow-v1:runes" };
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([frozen]));
        p.Examples[^1]=E("measure","e\u0301",1);
        Assert.DoesNotContain(HarnessDataFlow.Infer([p]).Projects.Single().Examples,e=>e.Via!=null);
    }

    private static Dictionary<string,string> Fields(string value) => new()
    {
        ["01.id"]=value, ["02.order"]=value, ["02.body"]="record-"+value,
        ["03.digest"]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("record-"+value)))
    };

    [Fact]
    public void ChecksUnseenThreeStepDataAndAbstainsOnAmbiguity()
    {
        var rows = new[]{"a","b","c"}.Select(Fields).ToArray();
        var model = HarnessToolDependencies.Learn(rows)!;
        Assert.Equal(2,model.Links.Count);
        var next = Fields("other");
        Assert.True(model.Verify(next));
        next["02.order"]="old";
        Assert.False(model.Verify(next));
        next=Fields("other"); next["03.digest"]=rows[0]["03.digest"];
        Assert.False(model.Verify(next));
        next.Remove("02.body");
        Assert.False(model.Verify(next));
        Assert.Null(HarnessToolDependencies.Learn([rows[0],rows[0],rows[0]]));
        foreach (var row in rows) row["01.lookalike"]=row["01.id"];
        Assert.Single(HarnessToolDependencies.Learn(rows)!.Links);
    }

    [Fact]
    public void FieldOrderIsNumericAndDoesNotConfuseAliasesOfTheSameStep()
    {
        var rows = new[]{"a","b","c"}.Select(v => new Dictionary<string,string>
            { ["2.code"]=v, ["10.token"]=v }).ToArray();
        var edge = Assert.Single(HarnessToolDependencies.Learn(rows)!.Links);
        Assert.Equal("2.code",edge.From);
        foreach (var r in rows)
        {
            r.Remove("10.token");
            r["02.other"]=r["2.code"];
        }
        Assert.Null(HarnessToolDependencies.Learn(rows));
    }

    [Fact]
    public void SupplementaryAndStateContractsRequireIndependentAgreement()
    {
        var p=Text();
        var few=p.Examples[..^2].Append(E("measure","|",1) with { Via=["encode.js"] }).ToArray();
        var mismatch=p with { Examples=few, Requirement="All unlisted characters stay unchanged. measure takes the first result directly and returns the number of Unicode code points of the resulting string." };
        Assert.DoesNotContain(HarnessDataFlow.Infer([mismatch]).Decisions,d=>d.Module=="measure.js");
        few[^1]=E("measure","|",3) with { Via=["encode.js"] };
        var plan=HarnessDataFlow.Infer([mismatch]);
        Assert.Contains(plan.Decisions,d=>d.Relation=="flow-v1:runes");
        Assert.Throws<InvalidDataException>(()=>new HarnessProjectCatalog([plan.Projects.Single() with { Requirement="Measure bytes." }]));
    }
}
