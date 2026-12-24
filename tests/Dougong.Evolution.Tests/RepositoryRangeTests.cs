using System.Text.Json;

namespace Dougong.Evolution.Tests;

public class RepositoryRangeTests
{
    private static RepositoryUpstream Plan(string body) =>
        new([new("lib/pay.js",1,"pay")],new Dictionary<string,string>{{"lib/pay.js",body}},
            "Correct the total for partial payments.",[],true);

    private static JsonElement Submit(int line,int end,string anchor,string text) =>
        JsonSerializer.SerializeToElement(new {edits=new[]{new{line,end,anchor,text}}});

    private const string Source="function pay(v) {\n  return v.total;\n}";

    [Fact]
    public void MatchingBlockCanIncludeExactOriginalLines()
    {
        var plan=Plan(Source);
        var range=Assert.Single(plan.Expand(Submit(1,2,"function pay(v) {\n  return v.total;","function pay(v) {\n  return v.net;")));
        Assert.Equal(2,range.End);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(1,2,"function pay(v) {\n  return v.tax;","wrong")));
    }

    [Fact]
    public void DuplicateCloseIsRemovedOnlyForUnambiguousBalancedReplacement()
    {
        var plan=Plan(Source);
        const string replacement="function pay(v) {\n  return v.net;\n}";
        var edit=Assert.Single(plan.Expand(Submit(1,2,"function pay(v) {",replacement)));
        Assert.Equal("function pay(v) {\n  return v.net;",edit.Text);
        Assert.Equal(2,edit.End);
        Assert.Equal(replacement,Assert.Single(plan.Expand(Submit(1,3,"function pay(v) {",replacement))).Text);
        const string literal="function pay(v) {\n  return '}';\n}";
        Assert.Equal(literal,Assert.Single(plan.Expand(Submit(1,2,"function pay(v) {",literal))).Text);
    }

    [Fact]
    public void ARangeCannotSpanHiddenSource()
    {
        var plan=Plan("function pay(v) {\n  // protected\n  return v.total;\n}");
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(1,2,"function pay(v) {","wrong")));
    }

    [Fact]
    public void AShiftedAnchorMustBeUniqueAndAdjacent()
    {
        const string line="  const total = v.amount;";
        var plan=Plan("function pay(v) {\n"+line+"\n  return total;\n}");
        Assert.Equal(2,Assert.Single(plan.Expand(Submit(3,3,line,"  const total = v.net;"))).Start);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(4,4,line,"wrong")));
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(3,3,"other","wrong")));
    }

    [Fact]
    public void VerifiedExampleRequiresUniqueVisibleStatementAndMatchingSymptom()
    {
        const string statement="  const due = calculateTotal(invoice);";
        var h=new RepositoryLesson(new string('a',40),"Payment balance rounding","-  const due = invoice.amount;\n+"+statement,[true,false],[true,true]);
        RepositoryUpstream Review(string issue,string extra,params RepositoryLesson[] history)=>
            new([new("app/a.js",1,"pay")],new Dictionary<string,string>{{"app/a.js","function pay(invoice) {\n"+statement+"\n"+extra+"\n}"}},issue,history,true);
        const string issue="Rounding a payment balance fails";
        var plan=Review(issue,"",h);
        Assert.Single(plan.Evidence);
        Assert.Contains("Line 2 is a verified fix",plan.Prompt);
        Assert.DoesNotContain("invoice.amount",plan.Prompt);
        Assert.Empty(Review(issue,statement,h).Evidence);
        Assert.Empty(Review(issue,"",h,h with {Commit=new string('b',40)}).Evidence);
        Assert.Empty(Review("Payment balance cancellation","",h).Evidence);
        Assert.Empty(Review(issue,"",h with {After=[false,true]}).Evidence);
    }

    [Fact]
    public void MultiLinePrefixCannotEraseUnmentionedSuffix()
    {
        var plan=Plan(Source);
        var edit=Assert.Single(plan.Expand(Submit(1,3,"function pay(v) {\n  return v.total;","function pay(v) {\n  return v.net;")));
        Assert.Equal(2,edit.End);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(1,3,"function pay(v) {\n  return v.total;","one line")));
    }

    [Fact]
    public void PrefixCanWrapButNeverDropTheRemainingStatements()
    {
        const string prefix="  for (const item of items) {\n    const total = item.price;";
        var plan=Plan("function pay(items) {\n"+prefix+"\n    emit(total);\n  }\n}");
        var wrap=prefix+"\n    if (total) {\n      emit(total);\n    }\n  }";
        Assert.Equal(5,Assert.Single(plan.Expand(Submit(2,5,prefix,wrap))).End);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(Submit(2,5,prefix,wrap.Replace("emit(total);","skip();"))));
    }
}
