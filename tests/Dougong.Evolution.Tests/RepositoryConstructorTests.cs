using System.Text.Json;
using Site=Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryConstructorTests
{
    private const string Issue="Print job construction should raise ValueError for negative or zero page count. Preserve positive page counts.";
    private const string Source="""
        class PrintJob:
            def __init__(self,
                         page_count=1):
                self.page_count = int(page_count)
                # keep this comment

                self.ready = True
        """;

    private static RepositoryUpstream View(string issue,string source,bool strategy=true)
    {
        RepositoryLesson lesson=new("old","prior","+    if n < 0:\n+        raise ValueError('bad')",[false,true],[true,true]);
        RepositorySemanticIndex index=new("local",new()
        {
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key("prior")]=[1,0]
        });
        return new([new("job.py",1,"PrintJob")],new Dictionary<string,string>{{"job.py",source}},
            issue,[lesson],true,index,[],strategyEnabled:strategy);
    }

    [Theory]
    [InlineData(Issue,"<=")]
    [InlineData("PrintJob initialization must raise ValueError for a negative page_count. Preserve zero and positive page_counts.","<")]
    public void AppliesOnlyTheOfferedStrategyAfterConversion(string issue,string comparison)
    {
        var view=View(issue,Source);
        var proposal=Assert.IsType<RepositorySuggestion>(view.Suggestion);
        Assert.Equal(7,proposal.Expected.Start);
        Assert.Equal([$"if self.page_count {comparison} 0:","    raise ValueError()"],proposal.Strategy.Lines);
        var call=JsonSerializer.SerializeToElement(new {edits=new[]{new {op="apply_strategy",target=proposal.Target,lines=Array.Empty<object>()}}});
        Assert.Equal(proposal.Expected,Assert.Single(view.Statements.Compile(call)));
        var summary=View(issue,Source,false);
        Assert.DoesNotContain("apply_strategy",summary.Reminder);
        Assert.Throws<InvalidDataException>(()=>summary.Statements.Compile(call));
    }

    [Theory]
    [InlineData("page_count=1","page_count=None")]
    [InlineData("page_count=1","page_count=0")]
    [InlineData("page_count=1","page_count=1, pagecount=2")]
    [InlineData("page_count=1","page_count=1, ValueError=None")]
    [InlineData("self.page_count = int(page_count)","self.page_count = max(int(page_count), 1)")]
    [InlineData("self.ready = True","self.page_count = 2")]
    [InlineData("self.ready = True","if self.page_count < 0: raise ValueError()")]
    [InlineData("def __init__","@decorator\n    def __init__")]
    [InlineData("self.ready = True","self.ready = True\n    def __setattr__(self, key, value): pass")]
    [InlineData("self.page_count = int(page_count)","'''\n        self.page_count = int(page_count)\n        self.foo = 3\n        '''")]
    public void UnsafeConstructorsAbstain(string from,string to)
        =>Assert.Null(View(Issue,Source.Replace(from,to)).Suggestion);

    [Theory]
    [InlineData("negative or zero","negative only when running")]
    [InlineData("positive","zero and positive")]
    [InlineData("Print job","Other")]
    [InlineData("page count","delay")]
    public void ConflictingOrUnrelatedRequestsAbstain(string from,string to)
        =>Assert.Null(View(Issue.Replace(from,to),Source).Suggestion);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MethodAndArgumentCanDisambiguateProvidersOnlyForAdvice(bool ambiguous)
    {
        const string issue="Generating a positive sample must raise ValueError for negative or zero upper_limit.";
        Site[] sites=[new("wrong.py",1,"Other"),new("a.py",1,"Provider"),new("b.py",1,"Provider")];
        const string provider="class Provider:\n    def sample(\n        self, upper_limit=None):\n        return upper_limit * 2";
        var files=new Dictionary<string,string>{
            ["wrong.py"]="class Other:\n    def random(self, n):\n        return n * 2",
            ["a.py"]=provider,["b.py"]=ambiguous?provider:provider.Replace("sample","different")};
        var rows=files.SelectMany(pair=>pair.Value.Split('\n').Select((line,i)=>(pair.Key,i+1,line))).ToArray();
        var result=RepositoryReminder.Resolve(issue,sites,rows,new HashSet<int>(),new(sites[0],"ranked-by-symptoms",[]));
        if(ambiguous)Assert.Null(result.Decision.Site);
        else
        {
            Assert.Equal(sites[1],result.Decision.Site);
            Assert.True(result.Retargeted);
            Assert.Contains("upper_limit in sample",result.Advice);
        }
    }
}
