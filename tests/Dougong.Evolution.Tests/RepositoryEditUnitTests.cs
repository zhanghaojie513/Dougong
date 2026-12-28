using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryEditUnitTests
{
    private static RepositoryUpstream View(string arg="a")=>new([new("ledger.py",1,"balance")],
        new Dictionary<string,string>{{"ledger.py",$"def balance(a, b):\n    x = (\n        {arg} +\n        b  # )\n    )\n    return x"}},
        "Compute balance.",[],true);

    private static string[] Keys(RepositoryUpstream view)=>Regex.Matches(view.Statements.Render(view.LinePrompt),
        @"(?m)^([0-9A-F]{8})\|").Select(m=>m.Groups[1].Value).ToArray();
    private static object Edit(string target,string op,string? code)=>new {target,op,
        lines=code==null?[]:new[]{new {depth=2,code}}};
    private static JsonElement Args(params object[] edits)=>JsonSerializer.SerializeToElement(new {edits});

    [Fact]
    public void MultilineCoordinatesAreOpaqueAndBoundToEveryRow()
    {
        var view=View();
        var keys=Keys(view);
        Assert.Equal(3,keys.Length);
        var edit=Args(Edit(keys[1],"replace","x = a - b"));
        Assert.Equal(new RepositoryRange("ledger.py",2,5,"    x = a - b"),Assert.Single(view.Statements.Compile(edit)));
        Assert.Throws<InvalidDataException>(()=>View("a * 2").Statements.Compile(edit));
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Args(
            new {target=keys[1],through=keys[2],op="delete",lines=Array.Empty<object>()})));
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Args(Edit(keys[1],"replace","x = a"),Edit(keys[1],"delete",null))));
    }

    [Fact]
    public void InsertAndReplaceAreFusedIndependentlyOfWireOrder()
    {
        var view=View();
        var key=Keys(view)[1];
        var insert=Edit(key,"insert","a = abs(a)");
        var replace=Edit(key,"replace","x = a + b");
        var a=view.Statements.Compile(Args(insert,replace));
        Assert.Equal(a,view.Statements.Compile(Args(replace,insert)));
        Assert.Equal(new RepositoryRange("ledger.py",2,5,"    a = abs(a)\n    x = a + b"),Assert.Single(a));
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Args(insert,insert)));
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Args(insert,Edit(key,"delete",null))));
    }

    [Theory]
    [InlineData("a.py",3,"    b)",true)]
    [InlineData("a.py",4,"    b)",false)]
    [InlineData("b.py",3,"    b)",false)]
    [InlineData("a.py",3,"def sibling():",false)]
    public void SegmentsNeverCrossGapsFilesOrDeclarations(string path,int line,string code,bool together)
    {
        var units=new RepositoryEditUnits([("a.py",2,"    x = fn("),(path,line,code)],
            new(){{"11111111",1},{"22222222",2}});
        Assert.Equal(together?1:2,units.Slices.Count);
        Assert.Equal(together,units.Slices.Values.Any(s=>s.First!=s.Last));
    }

    [Fact]
    public void DelimitersInsideStringsAndCommentsDoNotAbsorbNeighbors()
    {
        var units=new RepositoryEditUnits([("a.py",2,"    x = '([#' # ("),("a.py",3,"    return x")],
            new(){{"11111111",1},{"22222222",2}});
        Assert.Equal(2,units.Slices.Count);
    }

    [Theory]
    [InlineData("Invoice packing must raise ValueError for negative copies.", "pack_invoice")]
    [InlineData("Invoice and receipt packing must raise ValueError for negative copies.", null)]
    [InlineData("Packing must raise ValueError for negative copies.", null)]
    public void OnlyUniqueSubjectEvidenceResolvesEquivalentAdvice(string issue,string? expected)
    {
        var history=new RepositoryLesson(new string('b',40),"Reject negative counts.",
            "+    if n < 0:\n+        raise ValueError()",[true,false],[true,true]);
        var index=new RepositorySemanticIndex("control",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(history.Summary)]=[1,0]});
        var source=new Dictionary<string,string>{{"packing.py",
            "def pack_receipt(copies):\n    return [1] * copies\ndef pack_invoice(copies):\n    return [2] * copies"}};
        var view=new RepositoryUpstream([new("packing.py",1,"pack_receipt"),new("packing.py",3,"pack_invoice")],
            source,issue,[history],true,index,[]);
        Assert.Equal(2,view.Decisions.Count(d=>d.Stage=="eligible"));
        if(expected==null)Assert.Empty(view.Evidence);
        else
        {
            Assert.Equal(history.Commit,Assert.Single(view.Evidence));
            Assert.Equal(expected,Assert.Single(view.Matches).Site!.Name);
        }
    }

    [Fact]
    public void SharedNameEvidenceOutweighsAnIsolatedHelperToken()
    {
        const string issue="Calculating freight charges for a parcel must raise ValueError for negative weight.";
        var lesson=new RepositoryLesson(new string('c',40),"Reject negative counts.",
            "+    if n < 0:\n+        raise ValueError()",[true,false],[true,true]);
        var index=new RepositorySemanticIndex("control",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[1,0]});
        var source=new Dictionary<string,string>{{"freight.py",
            "def parcel_volume(n):\n    return n * 2\ndef calculate_freight_charges(n):\n    return n * 3\ndef list_freight_charges(n):\n    return n * 4"}};
        var view=new RepositoryUpstream([new("freight.py",1,"parcel_volume"),new("freight.py",3,"calculate_freight_charges"),
            new("freight.py",5,"list_freight_charges")],source,issue,[lesson],true,index,[]);
        Assert.Equal(3,view.Decisions.Count(d=>d.Stage=="eligible"));
        Assert.Equal("calculate_freight_charges",Assert.Single(view.Matches).Site!.Name);
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void EntryPositionPreservesDocumentationAndVerbatimContext(bool doc,bool echo)
    {
        var signature="def dispatch(batch):";
        var source=signature+"\n"+(doc?"    \"\"\"Route the batch.\"\"\"\n":"")+"    route(batch)\n    return batch";
        var view=new RepositoryUpstream([new("queue.py",1,"dispatch")],
            new Dictionary<string,string>{{"queue.py",source}},"Dispatch.",[],true);
        var target=Keys(view)[0];
        var lines=new List<object>{new {depth=0,code=signature},new {depth=1,code="if not batch:"},
            new {depth=2,code="return None"}};
        if(echo)lines.Add(new {depth=1,code="route(batch)"});
        JsonElement Request()=>Args(new {op="replace",target,lines});
        var range=Assert.Single(view.Statements.Compile(Request()));
        Assert.Equal(doc?3:2,range.Start);
        Assert.Equal(range.Start,range.End);
        Assert.Equal("    if not batch:\n        return None\n    route(batch)",range.Text);
        lines.Add(new {depth=1,code="consume(batch)"});
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Request()));
        lines[0]=new {depth=0,code="def dispatch(batch,extra):"};
        lines.RemoveAt(lines.Count-1);
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Request()));
    }
}
