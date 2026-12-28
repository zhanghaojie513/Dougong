using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

/// <summary>Synthetic controls. No upstream manifest, target revision, grader or model is used.</summary>
public sealed class RepositoryContractAcceptanceTests
{
    private const string Empty="+    if not records:\n+        return None";
    private const string Negative="+    if depth < 0:\n+        raise ValueError('bad depth')";
    private const string Order="-    while pending[k] > pivot:\n+    while pivot < pending[k]:";

    [Theory]
    [InlineData(Empty,"Return None for an empty inbox.","return mail[0]",true)]
    [InlineData(Empty,"Return [] for an empty inbox.","return mail[0]",false)]
    [InlineData(Empty,"Return None for an empty inbox.","return len(mail)",false)]
    [InlineData(Empty,"Return None for an empty inbox.","if not mail: return None\n    return mail[0]",false)]
    [InlineData(Empty,"Return None for an empty inbox.","return other[0]",false)]
    [InlineData(Negative,"Raise ValueError on negative capacity.","return bytearray(mail)",true)]
    [InlineData(Negative,"Raise ValueError on negative capacity.","return bytearray(other)",false)]
    [InlineData(Negative,"Raise TypeError on negative capacity.","return bytearray(mail)",false)]
    [InlineData(Negative,"Allow negative capacity. Raise ValueError on overflow.","return bytearray(mail)",false)]
    [InlineData(Order,"Compare records only by less-than.","if mail[i] >= mail[j]:",true)]
    [InlineData(Order,"Compare records only by less-than.","if mail[i] < mail[j]:",false)]
    [InlineData(Order,"Compare timestamps by equality.","if mail[i] >= mail[j]:",false)]
    public void TransferRequiresCompatibleOperationAndEffect(string diff,string issue,string statement,bool accept)
    {
        var lesson=new RepositoryLesson(new string('f',40),"Independent precedent",diff,[false,true],[true,true]);
        var index=new RepositorySemanticIndex("synthetic",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[.7f,.7f]});
        var ranked=index.Rank(issue,[lesson],("def route(mail):\n    "+statement).Split('\n'));
        if(accept)Assert.NotNull(Assert.Single(ranked).Advice);
        else Assert.Empty(ranked);
    }

    private static RepositoryUpstream Plan()=>new([new("queue.py",1,"dispatch")],
        new Dictionary<string,string>{{"queue.py","def dispatch(queue):\n    if queue:\n        return queue.pop(0)\n    return None"}},
        "Handle the next request.",[],true);

    private static string Id(RepositoryUpstream view,int i)=>
        Regex.Matches(view.LinePrompt,@"(?m)^([A-F0-9]{8})\|")[i].Groups[1].Value;

    [Fact]
    public void InsertsRelativeBlockAndPreservesUneditedContext()
    {
        var view=Plan();
        var args=JsonSerializer.SerializeToElement(new {edits=new object[]{
            new {target=Id(view,2),find="pop(0)",text="pop()"},
            new {target=Id(view,1),before=true,text="if queue is None:\n    return None"}}});
        Assert.Null(ToolSchemaValidator.Validate(view.LineSchema,args));
        var edits=view.ExpandLines(args);
        Assert.Equal("        return queue.pop()",edits.Single(e=>e.Start==3).Text);
        Assert.Equal("    if queue is None:\n        return None\n    if queue:",edits.Single(e=>e.Start==2).Text);
    }

    [Theory]
    [InlineData("u","q",false)]
    [InlineData("lost","q",false)]
    [InlineData("queue","q\nreturn",false)]
    [InlineData("queue","q",true)]
    public void RejectsAmbiguousOrConflictingFragments(string find,string text,bool before)
    {
        var view=Plan();
        Assert.Throws<InvalidDataException>(()=>view.ExpandLines(JsonSerializer.SerializeToElement(
            new {edits=new[]{new {target=Id(view,2),find,text,before}}})));
    }

    [Fact]
    public void BudgetAccountsForEncodedPayloadAndReservesCompletionSpace()
    {
        var small=RepositoryOutputBudget.For(3,80);
        var large=RepositoryOutputBudget.For(500,48000);
        Assert.True(large.OutputTokens>small.OutputTokens);
        Assert.Equal(32,large.Edits);
        Assert.True(large.OutputTokens>=large.PayloadBytes+2048);
        JsonElement Request(char c)=>JsonSerializer.SerializeToElement(new {edits=new[]{new {target="01010101",text=new string(c,1600)}}});
        small.Validate(Request('a'));
        Assert.Throws<InvalidDataException>(()=>small.Validate(Request('码')));
    }

    [Theory]
    [InlineData("Keep expired tickets in the queue.",true)]
    [InlineData("Never keep expired tickets in the queue.",false)]
    [InlineData("Remove expired tickets.",false)]
    [InlineData("Keep active entries.",false)]
    [InlineData("Keep expired subscriptions.",false)]
    [InlineData("Invoices include expired tickets. Keep valid entries.",false)]
    public void FuzzySimilarityCannotEstablishAnEffect(string issue,bool accept)
    {
        var lesson=new RepositoryLesson(new string('e',40),"Retain expired tickets.",
            "-    return pending[0]\n+    return pending[-1]",[false,true],[true,true]);
        var index=new RepositorySemanticIndex("synthetic",new(){
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key(lesson.Summary)]=[1,0]});
        Assert.Equal(accept,index.Rank(issue,[lesson],["    return records[0]"]).Length==1);
    }

    [Theory]
    [InlineData("if paused:\n    return False",true)]
    [InlineData("    if paused:\n        return False",true)]
    [InlineData("  if paused:\n      return False",false)]
    [InlineData("    if paused:\nreturn False",false)]
    public void InsertionAllowsOnlyExactOrRelativeIndentation(string text,bool safe)
    {
        var view=Plan();
        var args=JsonSerializer.SerializeToElement(new {edits=new[]{new {target=Id(view,1),before=true,text}}});
        if(!safe)Assert.Throws<InvalidDataException>(()=>view.ExpandLines(args));
        else Assert.Equal("    if paused:\n        return False\n    if queue:",Assert.Single(view.ExpandLines(args)).Text);
    }

    [Fact]
    public void ExactStatementReplacementOwnsOnlyOneIndent()
    {
        var view=Plan();
        var args=JsonSerializer.SerializeToElement(new {edits=new[]{new {target=Id(view,1),find="if queue:",text="    if enabled:"}}});
        Assert.Equal("    if enabled:",Assert.Single(view.ExpandLines(args)).Text);
    }
}
