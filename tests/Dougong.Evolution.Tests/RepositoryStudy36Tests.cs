using System.Text.Json;
using System.Text.RegularExpressions;
using Site=Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryStudy36Tests
{
    [Theory]
    [InlineData("Splitting records into pages loses a tail.", "single-choice")]
    [InlineData("Fix pages with uneven sizes.", "single-choice")]
    [InlineData("Fix pages.", "policy-single-target")]
    [InlineData("Fix `pages`.", "policy-single-target")]
    [InlineData("Fix function pages.", "policy-single-target")]
    [InlineData("Fix split_rows.", "policy-single-target")]
    public void OrdinaryNounsRankWithoutLocking(string issue,string mode)
    {
        Site[] sites=[new("p.py",1,"pages"),new("p.py",3,"split_rows")];
        var files=new Dictionary<string,string>{{"p.py","def pages(x):\n    return split_rows(x)\ndef split_rows(x):\n    return x"}};
        var result=RepositoryEditBoundary.Resolve(issue,sites,files);
        Assert.Equal(mode,result.Mode);
        if(mode=="single-choice")
        {
            Assert.Equal(2,result.Allowed.Length);
            Assert.Equal(sites,RepositoryProtection.Required(sites,[],result));
        }
        else Assert.Single(result.Allowed);
    }

    [Theory]
    [InlineData("NaN","nan")]
    [InlineData("NaNs","nan")]
    [InlineData("QoS","qos")]
    public void AbbreviationCompetesWithGenericResults(string term,string token)
    {
        var index=$"abc:p.py:1:def is_{token}(x):\nabc:p.py:2:    return x != x\nabc:p.py:3:def conversion(x):\nabc:p.py:4:    return float(x)";
        Assert.Contains(RepositorySymptoms.Locate(index,$"{term} detection misses decimal values during conversion."),s=>s.Name=="is_"+token);
        Assert.DoesNotContain(token,RepositoryDeclarationIndex.Words("ordinary"+term+"Tail"));
    }

    private static RepositoryUpstream View()=>new([new("q.py",1,"Queue")],
        new Dictionary<string,string>{{"q.py","class Queue:\n    def __init__(self, limit):\n        if limit:\n            self.limit = limit"}},
        "Queue limit.",[],true);

    private static JsonElement Request(RepositoryUpstream view,string op,int row,params (int depth,string code)[] lines)
    {
        var id=Regex.Matches(view.Statements.Render(view.LinePrompt),@"(?m)^([0-9A-F]{8})\|")[row].Groups[1].Value;
        return JsonSerializer.SerializeToElement(new {edits=new[]{new{op,target=id,lines=lines.Select(l=>new{l.depth,l.code})}}});
    }

    [Fact]
    public void EchoedOpenHeaderIsUntouched()
    {
        var view=View();
        JsonElement Echo(string last)=>Request(view,"replace",1,(0,"def __init__(self, limit):"),(1,"if limit < 0:"),(2,"raise ValueError()"),(1,last));
        var expected=new RepositoryRange("q.py",3,3,"        if limit < 0:\n            raise ValueError()\n        if limit:");
        Assert.Equal(expected,Assert.Single(view.Statements.Compile(Echo("if limit:"))));
        Assert.Equal(expected,Assert.Single(view.Statements.Compile(Request(view,"entry_guard",1,(0,"if limit < 0:"),(0,"raise ValueError()")))));
        Assert.Equal(expected,Assert.Single(view.Statements.Compile(Request(view,"entry_guard",1,(0,"if limit < 0:"),(1,"raise ValueError()")))));
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Echo("if limit > 0:")));
    }

    [Theory]
    [InlineData(0,0,"return None")]
    [InlineData(2,0,"return None")]
    [InlineData(1,2,"return None")]
    [InlineData(1,0,"pass")]
    [InlineData(1,0,"return None; print(2)")]
    public void GuardRejectsWrongTargetLayoutOrExit(int row,int depth,string code)
    {
        var view=View();
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Request(view,"entry_guard",row,(0,"if not limit:"),(depth,code))));
    }

    [Theory]
    [InlineData("Preserve backward compatibility. Fix `pages`.","pages")]
    [InlineData("Preserve `pages`. Fix `chunks`.","chunks")]
    [InlineData("Fix `pages` and keep `chunks` untouched.","pages")]
    [InlineData("Fix pages, preserving `chunks`.","pages")]
    [InlineData("Fix pages without changing `chunks`.","pages")]
    [InlineData("Fix `pages`. Preserve `pages` ordering.",null)]
    public void PreservationCannotAuthorizeAnotherDeclaration(string issue,string? expected)
    {
        Site[] sites=[new("q.py",1,"pages"),new("q.py",3,"chunks")];
        var files=new Dictionary<string,string>{{"q.py","def pages(x):\n    return x\ndef chunks(x):\n    return x"}};
        RepositoryEditBoundary.Resolution Resolve()=>RepositoryEditBoundary.Resolve(issue,sites,files);
        if(expected==null)Assert.Throws<InvalidDataException>(()=>Resolve());
        else Assert.Equal(expected,Assert.Single(Resolve().Allowed).Name);
    }

    [Fact]
    public void FullPathDisambiguatesAnExplicitName()
    {
        Site[] sites=[new("a/p.py",1,"parse"),new("b/p.py",1,"parse")];
        var files=sites.ToDictionary(s=>s.Path,_=>"def parse(x):\n    return x");
        var choice=RepositoryEditBoundary.Resolve("Fix `parse` in b/p.py.",sites,files);
        Assert.Equal("b/p.py",Assert.Single(choice.Allowed).Path);
        Assert.Equal("single-choice",RepositoryEditBoundary.Resolve("Fix `parse`.",sites,files).Mode);
    }

    [Theory]
    [InlineData("'doc'")]
    [InlineData("r\"doc\"")]
    [InlineData("('doc')")]
    public void UnprovenDocstringsBlockEntryGuards(string line)
    {
        var view=new RepositoryUpstream([new("q.py",1,"run")],
            new Dictionary<string,string>{{"q.py",$"def run(x):\n    {line}\n    return x"}},"Run.",[],true);
        Assert.Throws<InvalidDataException>(()=>view.Statements.Compile(Request(view,"entry_guard",0,(0,"if not x:"),(0,"return 0"))));
    }

    [Fact]
    public void TwoHopImplementationBeatsReverseCallerWithoutLosingProtection()
    {
        var graph=new RepositoryCallGraph();
        Site root=new("q.py",1,"load"), sibling=new("q.py",4,"copy"), wrapper=new("q.py",7,"route"),
            reverse=new("q.py",10,"backup"), weak=new("q.py",13,"local"), strong=new("q.py",16,"remote");
        graph.AddFile("q.py",[]);
        graph.Add(root,["return route(x)"]);
        graph.Add(sibling,[]);
        graph.Add(reverse,["return copy(x)"]);
        graph.Add(wrapper,["return local(x) or remote(x)"]);
        graph.Add(weak,[]);
        graph.Add(strong,[]);
        var edges=graph.Expand([root,sibling],out var direct,new Dictionary<Site,double>{{strong,10}});
        Assert.Equal([wrapper,strong],edges.Select(e=>e.Callee));
        Assert.Contains(direct,e=>e.Callee==weak);
    }
}
