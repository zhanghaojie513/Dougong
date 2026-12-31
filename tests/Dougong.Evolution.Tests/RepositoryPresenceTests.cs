using System.Text.Json;
using Site=Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryPresenceTests
{
    private const string Problem="The renderer must preserve the row label even when it is falsy. Only None means missing.";
    private const string Change="-        if self.cache:\n+        if self.cache is not None:";
    private const string Echo=Change+"\n+            return self.cache\n             return self.cache";
    private const string Source="""
        class Renderer:
            def render(self, row_label):
                if row_label:
                    return str(row_label)
                return 'missing'
        """;

    private static RepositoryUpstream View(string source=Source,string issue=Problem,string diff=Change,
        bool enabled=true,bool similar=true,bool verified=true)
    {
        RepositoryLesson witness=new("w","previous",diff,[false,true],[verified,true]);
        RepositorySemanticIndex vectors=new("fixture",new()
        {
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key("previous")]=similar?[1,0]:[0,1]
        });
        return new([new Site("example.py",1,"Renderer")],new Dictionary<string,string>{{"example.py",source}},
            issue,[witness],true,vectors,[],strategyEnabled:enabled);
    }

    [Theory]
    [InlineData(Change)]
    [InlineData(Echo)]
    public void TransfersOnlyThePredicate(string diff)
    {
        var view=View(diff:diff);
        var proposal=Assert.IsType<RepositorySuggestion>(view.Suggestion);
        Assert.Equal(new RepositoryRange("example.py",3,3,"        if row_label is not None:"),proposal.Expected);
        Assert.DoesNotContain("self.cache",view.Reminder);
        var accept=JsonSerializer.SerializeToElement(new {edits=new[]{new {op="apply_strategy",target=proposal.Target,lines=Array.Empty<object>()}}});
        Assert.Equal(proposal.Expected,Assert.Single(view.Statements.Compile(accept)));
        var summary=View(diff:diff,enabled:false);
        Assert.DoesNotContain("apply_strategy",summary.Reminder);
        Assert.Throws<InvalidDataException>(()=>summary.Statements.Compile(accept));
        Assert.Equal(view.Statements.Schema.GetRawText(),summary.Statements.Schema.GetRawText());
    }

    [Theory]
    [InlineData(Change+"\n+            return self.cache")]
    [InlineData(Change+"\n+            return self.cache\n             return other")]
    [InlineData(Echo+"\n+        mutate()")]
    [InlineData("-    if x:\n+    if other is not None:")]
    [InlineData("-    if x():\n+    if x() is not None:")]
    [InlineData("-    if x:\n@@ another hunk\n+    if x is not None:")]
    public void RejectsUnrelatedOrUnwitnessedChanges(string diff)
        =>Assert.False(RepositoryPresence.Witness(diff));

    [Fact]
    public void RespectsHistoryAndSemanticThresholds()
    {
        Assert.Empty(View(similar:false).Evidence);
        Assert.Empty(View(verified:false).Evidence);
        Assert.Null(View(issue:Problem.Replace("must","must not")).Suggestion);
        Assert.Null(View(issue:Problem.Replace("row label","row offset")).Suggestion);
        Assert.Null(View(issue:Problem.Replace("Only None","Zero")).Suggestion);
    }

    [Fact]
    public void RejectsHiddenGuardsSentinelsAndCompoundUses()
    {
        Assert.Null(View(Source.Replace("if row_label:","if row_label and ready:")).Suggestion);
        Assert.Null(View(Source.Replace("if row_label:","row_label = () if unset else supplied\n        if row_label:")).Suggestion);
        Assert.Null(View(Source.Replace("if row_label:","'''\n        if row_label:\n        '''")).Suggestion);
        Assert.Null(View(Source.Replace("return 'missing'","if row_label:\n            return 1")).Suggestion);
    }

    [Fact]
    public void SelectsLateMethodInAllArms()
    {
        var padding=string.Concat(Enumerable.Range(0,200).Select(i=>$"    field_{i} = {i}\n"));
        var source=Source.Replace("    def render",padding+"    def render");
        var view=View(source);
        Assert.Equal(203,view.Suggestion!.Expected.Start);
        var cold=new RepositoryUpstream([new Site("example.py",1,"Renderer")],
            new Dictionary<string,string>{{"example.py",source}},Problem,[],true);
        Assert.Equal(cold.Shown["example.py"].Order(),view.Shown["example.py"].Order());
        Assert.Null(cold.Suggestion);
    }

    [Fact]
    public void TracesOnlyAnAdjacentNamedOperationResult()
    {
        var source=Source.Replace("if row_label:","r = self.lookup(row_label)\n        if r:");
        var issue=Problem.Replace("row label","lookup result");
        Assert.Equal("        if r is not None:",View(source,issue).Suggestion!.Expected.Text);
        Assert.Null(View(source.Replace("lookup","other"),issue).Suggestion);
    }

    [Fact]
    public void EmptyHistoryCanBootstrapSymptomSearchOnly()
    {
        var plan=new SdkPatchValidationPlan(Path.GetTempPath(),new string('a',40),[],
            [new("behavior",Path.GetFullPath("verify"),[],10)]);
        var task=new RepositoryRepairTask("sample",Problem,new(),plan){Upstream=true,SymptomOnly=true};
        static RepositoryRepair Load(RepositoryRepairTask task)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new RepositoryRepairBatch([task],[]));
            return new(bytes,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
        Assert.True(Load(task).UsesSymptomSearch(task.Id));
        Assert.Throws<InvalidDataException>(()=>Load(task with {SymptomOnly=false}));
    }
}
