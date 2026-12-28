using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryStatementTransferTests
{
    private sealed record Label(string Name,string Repository,string Lesson,string Issue,string Body,bool Applicable,string[] EquivalentWitnesses);
    private sealed record Probe(RepositoryLesson[] History,string Model,Dictionary<string,float[]> Vectors);

    [Fact]
    public void TransferIsMeasuredAgainstIndependentUpstreamContracts()
    {
        using var stream=typeof(RepositoryStatementTransferTests).Assembly.GetManifestResourceStream(
            "Dougong.Evolution.Tests.TransferLabels.json")!;
        var labels=JsonSerializer.Deserialize<Label[]>(stream)!;
        Assert.Equal(7,labels.Count(l=>l.Applicable));
        Assert.Equal(5,labels.Count(l=>!l.Applicable));
        // CI exercises the binding layer with deliberately indistinguishable vectors.
        // Pre-release runs also use the complete frozen corpus and real sentence vectors.
        var path=Environment.GetEnvironmentVariable("DOUGONG_TRANSFER_PROBE");
        var probe=path==null?null:JsonSerializer.Deserialize<Probe>(File.ReadAllBytes(path));
        var failures=new List<string>();
        foreach(var l in labels)
        {
            bool search=l.Repository=="pydash";
            var lesson=new RepositoryLesson(l.Lesson,"Witnessed contract",search?
                "+    if not items:\n+        return -1":"+    if size < 0:\n+        raise ValueError()",[false,true],[true,true]);
            var history=probe?.History??[lesson];
            var index=probe==null?new RepositorySemanticIndex("control",new(){
                [RepositorySemanticIndex.Key(l.Issue)]=[1,0],
                [RepositorySemanticIndex.Key(lesson.Summary)]=[1,0]}):
                new RepositorySemanticIndex(probe.Model,probe.Vectors.ToDictionary(p=>RepositorySemanticIndex.Key(p.Key),p=>p.Value));
            var files=new Dictionary<string,string>{{"module.py",$"def {l.Name}(data, key=None):\n    {l.Body}"}};
            var view=new RepositoryUpstream([new("module.py",1,l.Name)],files,l.Issue,history,true,index,[]);
            Assert.Equal(history.Length,view.Decisions.Count);
            var decision=Assert.Single(view.Decisions,d=>d.Commit==l.Lesson);
            var acceptable=l.EquivalentWitnesses.Append(l.Lesson).ToHashSet();
            if(l.Applicable ? view.Evidence.Length!=1 || !acceptable.Contains(view.Evidence[0])
                            : view.Evidence.Length!=0)
                failures.Add($"{l.Name} {decision.Stage} {decision.Similarity}/{decision.Threshold}");
        }
        Assert.True(failures.Count==0,string.Join(", ",failures));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyIdenticalBoundAdviceCanShareAWitness(bool conflict)
    {
        const string issue="Search should return -1 for empty data. Return None for empty data.";
        var history=new[]{"-1",conflict?"None":"-1"}.Select((value,i)=>new RepositoryLesson(
            new string((char)('a'+i),40),"Search"+i,"+    if not items:\n+        return "+value,
            [false,true],[true,true])).ToArray();
        var index=new RepositorySemanticIndex("control",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key("Search0")]=[1,0],
            [RepositorySemanticIndex.Key("Search1")]=[1,0]});
        var files=new Dictionary<string,string>{{"module.py","def search(data):\n    return data[0]"}};
        var view=new RepositoryUpstream([new("module.py",1,"search")],files,issue,history,true,index,[]);
        Assert.Equal(2,view.Matches.Length);
        Assert.Equal(conflict?0:1,view.Evidence.Length);
    }

    [Fact]
    public void RejectsDanglingHeaderOverAnOrdinaryStatement()
        =>Assert.Throws<InvalidDataException>(()=>Render((0,"if n:")));

    [Theory]
    [InlineData(0,2)]
    [InlineData(3,4)]
    [InlineData(6,3)]
    public void UniformDepthCanCarryOneUnambiguousWhitespaceTree(int margin,int width)
    {
        string Pad(int level)=>new(' ',margin+level*width);
        var actual=Render((4,Pad(0)+"for item in n:"),(4,Pad(1)+"if item:"),
            (4,Pad(2)+"return item"),(4,Pad(0)+"value = 0"));
        Assert.Equal(Render((0,"for item in n:"),(1,"if item:"),(2,"return item"),(0,"value = 0")),actual);
        Assert.Throws<InvalidDataException>(()=>Render((4,"if n:"),(4,Pad(1)+"return n"),(4," value = 0")));
        Assert.Throws<InvalidDataException>(()=>Render((4,"if n:"),(4,"  return n"),(4,"    value = 0")));
    }

    private static RepositoryRange Render(params (int depth,string code)[] statements)
    {
        var view=new RepositoryUpstream([new("unit.py",1,"compute")],
            new Dictionary<string,string>{{"unit.py","def compute(n):\n  value = n\n  return value"}},"Compute.",[],true);
        var target=Regex.Matches(view.LinePrompt,@"(?m)^([0-9A-F]{8})\|")[1].Groups[1].Value;
        var lines=statements.Select(s=>new {s.depth,s.code}).ToArray();
        var args=JsonSerializer.SerializeToElement(new {edits=new[]{new {target,op="replace",lines}}});
        return Assert.Single(view.Statements.Compile(args));
    }

    [Fact]
    public void DepthOwnsLayoutAcrossNestedBranchesAndSiblings()
    {
        var edit=Render((0,"   if n:"),(1,"if n > 1:"),(2,"   return n"),(1,"return 1"),(0,"    value = 0"));
        Assert.Equal("  if n:\n    if n > 1:\n      return n\n    return 1\n  value = 0",edit.Text);
    }

    [Fact]
    public void EveryRepresentableTranslationOfATreeCompilesIdentically()
    {
        for(int origin=0;origin<=10;origin++)
        {
            var edit=Render((origin,"if n:"),(origin+1,"if n > 1:"),(origin+2,"return n"),
                (origin+1,"return 1"),(origin,"value = 0"));
            Assert.Equal("  if n:\n    if n > 1:\n      return n\n    return 1\n  value = 0",edit.Text);
            Assert.Equal("  value = 1",Render((origin,"value = 1")).Text);
            Assert.Throws<InvalidDataException>(()=>Render((origin,"value = 1"),(origin+1,"return 1")));
        }
    }

    [Theory]
    [InlineData(1,"value = n",0)]
    [InlineData(0,"value = n",1)]
    [InlineData(0,"if n:",2)]
    [InlineData(0,"if n:",0)]
    [InlineData(0,"value = n\nreturn 1",0)]
    [InlineData(0,"  ",0)]
    public void RejectsAmbiguousTrees(int first,string code,int second)
        =>Assert.Throws<InvalidDataException>(()=>Render((first,code),(second,"return 0")));
}
