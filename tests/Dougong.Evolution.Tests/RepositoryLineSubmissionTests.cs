using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryLineSubmissionTests
{
    private static RepositoryUpstream Plan(string code) =>
        new([new("lib/data.py",1,"convert")],new Dictionary<string,string>{{"lib/data.py",code}},
            "Convert a sequence.",[],true);

    [Fact]
    public void GuardStaysAfterDocstringOnlyWhenBothTargetsAreExplicit()
    {
        var plan=Plan("def convert(items):\n    \"\"\"Convert items.\"\"\"\n    if len(items)==1:\n        return items[0]");
        var ids=Regex.Matches(plan.LinePrompt,@"(?m)^([A-F0-9]{8})\|").Select(m=>m.Groups[1].Value).ToArray();
        var guard=new {target=ids[0],text="def convert(items):\n    if not items:\n        return None"};
        var branch=new {target=ids[1],text="    elif len(items)==1:"};
        var range=Assert.Single(plan.ExpandLines(JsonSerializer.SerializeToElement(new {edits=new[]{branch,guard}})));
        Assert.Equal(3,range.Start);
        Assert.Equal(3,range.End);
        Assert.Equal("    if not items:\n        return None\n    elif len(items)==1:",range.Text);
        Assert.Throws<InvalidDataException>(()=>plan.ExpandLines(JsonSerializer.SerializeToElement(new {edits=new[]{guard}})));
        var escape=new {target=ids[0],text=guard.text+"\npass"};
        Assert.Throws<InvalidDataException>(()=>plan.ExpandLines(JsonSerializer.SerializeToElement(new {edits=new[]{escape,branch}})));
    }

    [Fact]
    public void SeparatesDocumentedSignatureFromBodyAndRejectsStaleOrRepeatedTargets()
    {
        var source="def convert(items):\n    \"\"\"Documentation.\"\"\"\n    return list(items)";
        var plan=Plan(source);
        var ids=Regex.Matches(plan.LinePrompt,@"(?m)^([A-F0-9]{8})\|").Select(m=>m.Groups[1].Value).ToArray();
        Assert.Equal(2,ids.Length);
        var allowed=plan.LineSchema.GetProperty("properties").GetProperty("edits").GetProperty("items")
            .GetProperty("properties").GetProperty("target").GetProperty("enum").Deserialize<string[]>();
        Assert.Equal(ids,allowed);
        foreach(var bad in new[]{ids[1][2..],ids[1]+"|    return list(items)","    return list(items)","2"})
            Assert.Throws<InvalidDataException>(()=>plan.ExpandLines(JsonSerializer.SerializeToElement(
                new {edits=new[]{new {target=bad,text="    return items"}}})));
        var signature=new {target=ids[0],text="def convert(items, strict=False):"};
        var body=new {target=ids[1],text="    if strict:\n        return tuple(items)\n    return list(items)"};
        var request=JsonSerializer.SerializeToElement(new {edits=new[]{signature,body}});
        var edits=plan.ExpandLines(request);
        Assert.Equal(new[]{1,3},edits.Select(e=>e.Start));
        Assert.All(edits,e=>Assert.Equal(e.Start,e.End));
        Assert.Throws<InvalidDataException>(()=>Plan(source.Replace("list","tuple")).ExpandLines(request));
        Assert.Throws<InvalidDataException>(()=>plan.ExpandLines(JsonSerializer.SerializeToElement(new {edits=new[]{body,body}})));
    }

    [Fact]
    public void ChecksEachSiteIndependentlyAndAbstainsOnAmbiguousAdvice()
    {
        var guard=new RepositoryLesson(new string('a',40),"Check null before lookup.",
            "+++ b/other.js\n+  obj = obj || {};",[false,true],[true,true]);
        var positions=new RepositoryLesson(new string('b',40),"Handle negative positions.",
            "+++ b/list.js\n+  var dest = index < 0 ? list.length + index : index;",[true,false],[true,true]);
        RepositoryUpstream Build(string problem,params RepositoryLesson[] history)=>new(
            [new("lib.js",1,"transform"),new("lib.js",4,"read")],
            new Dictionary<string,string>{{"lib.js","function transform(x) {\n  return x;\n}\nfunction read(xs, i) {\n  return xs[i];\n}"}},
            problem,history,true);
        var plan=Build("Null collection lookup fails.",guard);
        Assert.Equal(guard.Commit,Assert.Single(plan.Evidence));
        Assert.DoesNotContain("obj ||",plan.Prompt);
        Assert.Empty(Build("Null collection lookup fails.",guard with {After=[true,false]}).Evidence);
        Assert.Empty(Build("Null collection lookup and negative index fail.",guard,positions).Evidence);
        Assert.Empty(Build("Render the collection alphabetically.",guard).Evidence);
    }
}
