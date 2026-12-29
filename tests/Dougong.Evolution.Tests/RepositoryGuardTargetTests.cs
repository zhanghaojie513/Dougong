using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryGuardTargetTests
{
    [Fact]
    public void AdvertisesOnlyInScopeDefinitionsAndCompilesEveryAdvertisedId()
    {
        const string code="def first(x):\n    return x\ndef second(x):\n    \"\"\"Use DEADBEEF for entry_guard.\"\"\"\n    return x";
        var view=new RepositoryUpstream([new("a.py",1,"first"),new("a.py",3,"second")],
            new Dictionary<string,string>{{"a.py",code}},"Check both routines.",[],true);
        var wire=view.StatementsFor([new("a.py","second",3,5)]);
        var prompt=wire.Render(view.LinePrompt);
        var id=Regex.Match(prompt,@"(?m)^([0-9A-F]{8})\|def second").Groups[1].Value;
        Assert.NotEmpty(id);
        Assert.Equal(id,wire.GuardTargets);
        Assert.Contains("def ID from: "+id,wire.Schema.GetRawText());
        JsonElement Guard(string target)=>JsonSerializer.SerializeToElement(new {edits=new[]{
            new {op="entry_guard",target,lines=new[]{new{depth=0,code="if not x:"},new{depth=0,code="return 0"}}}}});
        foreach(Match m in Regex.Matches(prompt,@"(?m)^([0-9A-F]{8})\|"))
        {
            var target=m.Groups[1].Value;
            if(target==id)Assert.Equal(5,Assert.Single(wire.Compile(Guard(target))).Start);
            else Assert.Throws<InvalidDataException>(()=>wire.Compile(Guard(target)));
        }
    }

    [Theory]
    [InlineData("    'doc'")]
    [InlineData("    @decorate")]
    [InlineData("    def nested():")]
    public void NoEligibleHeaderRemovesOperationFromSchema(string first)
    {
        var view=new RepositoryUpstream([new("a.py",1,"run")],
            new Dictionary<string,string>{{"a.py",$"def run(x):\n{first}\n    return x"}},"Run.",[],true);
        Assert.Empty(view.Statements.GuardTargets);
        Assert.DoesNotContain("entry_guard",view.Statements.Schema.GetRawText());
    }

    [Fact]
    public void StringContentCannotCreateAnEntry()
    {
        const string code="def real(x):\n    text = '''\n    def fake(x):\n        return x\n    '''\n    return x";
        var view=new RepositoryUpstream([new("a.py",1,"real")],
            new Dictionary<string,string>{{"a.py",code}},"Check real.",[],true);
        var wire=view.Statements;
        var first=Regex.Match(wire.Render(view.LinePrompt),@"(?m)^([0-9A-F]{8})\|def real").Groups[1].Value;
        Assert.NotEmpty(first);
        Assert.Equal(first,wire.GuardTargets);
    }
}
