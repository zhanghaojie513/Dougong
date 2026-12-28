using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Tests;

/// <summary>Independent fixtures, with no access to study manifests, grades or reference patches.</summary>
public sealed class RepositoryBlockAcceptanceTests
{
    private static RepositoryUpstream View()=>new([new("bank.py",1,"settle"),new("bank.py",9,"refund")],
        new Dictionary<string,string>{{"bank.py","def settle(order):\n    # pricing policy\n    total = (\n        order.cost\n        + order.tax\n    )\n    return total\n\ndef refund(order):\n    return order.cost"}},
        "Adjust payment settlement.",[],true);

    private static string[] Keys(RepositoryUpstream view)=>Regex.Matches(view.LinePrompt,@"(?m)^([0-9A-F]{8})\|")
        .Select(m=>m.Groups[1].Value).ToArray();
    private static JsonElement Args(params object[] edits)=>JsonSerializer.SerializeToElement(new {edits});

    [Theory]
    [InlineData("total = sum((order.cost, order.tax))")]
    [InlineData("    total = sum((order.cost, order.tax))")]
    public void RangeUsesPhysicalCoordinatesAndPreservesNeighbors(string text)
    {
        var view=View();
        var keys=Keys(view);
        var range=Assert.Single(view.Blocks.Compile(Args(new {op="replace",target=keys[1],through=keys[4],text})));
        Assert.Equal(new RepositoryRange("bank.py",3,6,"    total = sum((order.cost, order.tax))"),range);
    }

    [Fact]
    public void NonoverlappingOperationsAreOrderIndependent()
    {
        var view=View();
        var keys=Keys(view);
        var insert=new {op="insert",target=keys[1],text="if order.closed:\n    return 0"};
        var remove=new {op="delete",target=keys[3],text=""};
        var left=view.Blocks.Compile(Args(insert,remove));
        Assert.Equal(left,view.Blocks.Compile(Args(remove,insert)));
        Assert.Equal("    if order.closed:\n        return 0\n    total = (",left[0].Text);
        Assert.Equal(5,left[1].Start);
        Assert.Empty(left[1].Text);
    }

    [Theory]
    [InlineData(0,1,"replace","pass")]
    [InlineData(1,3,"insert","pass")]
    [InlineData(4,1,"replace","pass")]
    [InlineData(5,7,"replace","pass")]
    [InlineData(1,4,"delete","pass")]
    [InlineData(1,4,"replace","")]
    [InlineData(1,4,"replace","  pass")]
    [InlineData(1,4,"replace","    pass\nreturn 0")]
    [InlineData(1,4,"fragment","total")]
    [InlineData(0,0,"delete","")]
    [InlineData(1,1,"insert","total = (")]
    public void InvalidBlockFailsAtomically(int first,int last,string op,string text)
    {
        var view=View();
        var keys=Keys(view);
        var request=Args(new {op="replace",target=keys[2],text="order.price"},
            new {op,target=keys[first],through=keys[last],text});
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(request));
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(Args(new {op,target=keys[first],through=keys[last],text})));
    }

    [Theory]
    [InlineData("")]
    [InlineData("    # hidden")]
    public void HiddenRowsBreakEditableIntervals(string gap)
    {
        var view=new RepositoryUpstream([new("bank.py",1,"settle")],
            new Dictionary<string,string>{{"bank.py",$"def settle(x):\n    y = x\n{gap}\n    return y"}},
            "Adjust settlement.",[],true);
        Assert.Contains("do not span this gap",view.LinePrompt);
        var keys=Keys(view);
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(Args(
            new {op="replace",target=keys[1],through=keys[2],text="return x"})));
    }

    [Fact]
    public void CannotMixFragmentAndStatementOrReuseCoordinates()
    {
        var view=View();
        var keys=Keys(view);
        var item=new {op="replace",target=keys[1],through=keys[4],text="total = 1"};
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(Args(item,new {op="delete",target=keys[3],text=""})));
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(Args(new {op="replace",target=keys[5],find="total",text="return 1"})));
        Assert.Throws<InvalidDataException>(()=>view.Blocks.Compile(Args(new {op="replace",target="FFFFFFFF",text="return 1"})));
    }

    [Theory]
    [InlineData("Raise ValueError for negative allocation size.","return bytearray(size)",true)]
    [InlineData("Negative allocation is supported, raise ValueError on overflow.","return bytearray(size)",false)]
    [InlineData("For negative allocation size, raise ValueError.","return bytearray(size)",true)]
    [InlineData("Raise ValueError for negative allocation size.","return 1 # bytearray(size)",false)]
    [InlineData("Raise ValueError for negative allocation size.","return 'bytearray(size)'",false)]
    [InlineData("Negative allocation is supported. Raise ValueError on overflow.","return bytearray(size)",false)]
    [InlineData("Raise ValueError for negative allocation size.","return size",false)]
    [InlineData("Raise ValueError for negative allocation size.","return bytearray(unrelated)",false)]
    [InlineData("Raise ValueError for negative allocation size.","if size < 0: return None",false)]
    public void EvidenceMustBindToOneRelevantDeclaration(string issue,string body,bool allowed)
    {
        var lesson=new RepositoryLesson(new string('c',40),"Reject a negative boundary.",
            "+    if count < 0:\n+        raise ValueError()",[true,false],[true,true]);
        var index=Index(issue,lesson);
        var files=new Dictionary<string,string>{{"bank.py","def allocation(size):\n    "+body+"\n\ndef widget(other):\n    return bytearray(other)"}};
        var view=new RepositoryUpstream([new("bank.py",1,"allocation"),new("bank.py",4,"widget")],files,issue,[lesson],true,index,[]);
        Assert.Equal(allowed,view.Evidence.Length==1);
        if(allowed)Assert.Equal("allocation",Assert.Single(view.Matches).Site!.Name);
    }

    [Theory]
    [InlineData("Reorder positive counters.",false)]
    [InlineData("Reorder negative counters.",true)]
    [InlineData("Reorder counters.",false)]
    public void IdenticalVectorsAndSyntaxCannotOverrideBoundary(string issue,bool allowed)
    {
        var lesson=new RepositoryLesson(new string('b',40),"Reorder negative counters.",
            "-    return data[0]\n+    return data[-1]",[true,false],[true,true]);
        var matches=Index(issue,lesson).Rank(issue,[lesson],["    return inventory[0]"]);
        Assert.Equal(allowed,matches.Length==1);
    }

    private static RepositorySemanticIndex Index(string issue,RepositoryLesson lesson)=>new("synthetic",new(){
        [RepositorySemanticIndex.Key(issue)]=[1,0],
        [RepositorySemanticIndex.Key(lesson.Summary)]=[1,0]});
}
