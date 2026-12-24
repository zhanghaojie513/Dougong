using System.Text.Json;

namespace Dougong.Evolution.Tests;

public class RepositoryDiscoveryTests
{
    private const string Index="""
        rev:tests/cart.py:1:def cart_price():
        rev:cart.py:2:def cart_price(items):
        rev:invoice.py:1:def invoice_price(items):
        """;
    private const string Issue="Cart price after discount. Retry nested delivery with shared budget. Capacity = limit - 1.";
    private static readonly RepositoryLesson Prior=new(new string('c',40),"Shared retry budget with nested calls",
        "def guard(field, limit):\n    return lambda fn: fn\n",[true,false],[true,true]);
    private static JsonElement Edit(int site,string code)=>JsonSerializer.SerializeToElement(new {site,expression="value",policy=code});

    [Fact]
    public void OrderedConversionBeatsReverseWithMoreMatchingTerms()
    {
        const string index="r:a.py:1:def decimal_to_binary(number):\nr:b.py:1:def bin_to_decimal(text):";
        Assert.Equal("b.py",new RepositoryDiscovery(index,"Binary to decimal conversion: report sign.",[]).Sites[0].Path);
        Assert.Equal("a.py",new RepositoryDiscovery(index,"Decimal to binary conversion: count digits.",[]).Sites[0].Path);
    }

    [Fact]
    public void OnlyBoundPolicyIsRemovedFromModelInput()
    {
        const string business="Cart price.\n\nInclude the discount.";
        const string full=business+"\n\nDelivery policy: "+Issue;
        var warm=new RepositoryDiscovery(Index,full,[Prior]);
        var cold=new RepositoryDiscovery(Index,full,[]);
        var files=new Dictionary<string,string>{{"cart.py","\ndef cart_price(items):"},{"invoice.py","def invoice_price(items):"}};
        Assert.Contains("computed_result = cart_price(*args)",warm.Prompt(files));
        Assert.Contains("computed_result = value = original(*args, **kwargs)",Assert.Single(warm.Expand(Edit(0,""),"service")).Text);
        Assert.Equal(business,warm.ModelProblem);
        Assert.Equal(full,cold.ModelProblem);
        Assert.Equal(warm.Sites,cold.Sites);
        Assert.Equal(Issue,new RepositoryDiscovery(Index,Issue,[Prior]).ModelProblem);
        Assert.Throws<InvalidDataException>(()=>warm.Expand(JsonSerializer.SerializeToElement(new {expression="exec('pass')"}),"service"));
        Assert.Contains("result = (value)",Assert.Single(warm.Expand(JsonSerializer.SerializeToElement(new {expression="report = value"}),"service")).Text);
    }

    [Fact]
    public void BothArmsSearchOnlyProductionDeclarationsAndAllowAlternativeChoices()
    {
        var cold=new RepositoryDiscovery(Index,Issue,[]);
        var warm=new RepositoryDiscovery(Index,Issue,[Prior]);
        Assert.Equal(cold.Sites,warm.Sites);
        Assert.Equal("cart.py",cold.Sites[0].Path);
        Assert.Equal("invoice.py",Assert.Single(cold.Expand(Edit(1,"return thunk()"),"service")).Path);
        Assert.Equal(2,cold.Sites.Length);
        var automatic=JsonSerializer.SerializeToElement(new {expression="value",policy="return thunk()"});
        Assert.Equal("cart.py",Assert.Single(cold.Expand(automatic,"service")).Path);
        Assert.Throws<InvalidDataException>(()=>cold.Expand(automatic,"bad name"));
        Assert.DoesNotContain("policy",warm.Schema.GetRawText());
        Assert.Contains("policy",cold.Schema.GetRawText());
        Assert.Throws<InvalidDataException>(()=>cold.Expand(Edit(-1,"return thunk()"),"service"));
        Assert.Throws<InvalidDataException>(()=>warm.Expand(Edit(2,"return thunk()"),"service"));
    }

    [Fact]
    public void RetrievalRequiresDistinctUnambiguousWitnessedHistory()
    {
        Assert.Equal(Prior,new RepositoryDiscovery(Index,Issue,[Prior]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,Issue,[Prior,Prior]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,Issue,[Prior with {Before=[true,true]}]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,Issue,[Prior with {After=[true,false]}]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,Issue+Prior.Summary,[Prior]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,"Cart price after discount",[Prior]).Lesson);
    }

    [Fact]
    public void RetrievedHistoryIsOptionalAndOnlyExpandsAtTheSelectedDeclaration()
    {
        var plan=new RepositoryDiscovery(Index,Issue,[Prior]);
        Assert.Null(new RepositoryDiscovery(Index,Issue+" Concurrent quota = limit + 1.",[Prior]).Lesson);
        Assert.Null(new RepositoryDiscovery(Index,Issue.Replace("limit - 1","limit - 1 * 2"),[Prior]).Lesson);
        var edit=JsonSerializer.SerializeToElement(new {site=0,expression="value"});
        var patch=Assert.Single(plan.Expand(edit,"service"));
        Assert.Equal((2,2),(patch.Start,patch.End));
        Assert.EndsWith("@_adapt_call\ndef cart_price(items):",patch.Text);
        Assert.Contains("def guard(field, limit):",patch.Text);
        Assert.Contains("return _prior(ctx, limit - 1, thunk)",patch.Text);
        Assert.Throws<InvalidDataException>(()=>new RepositoryDiscovery(Index,Issue,[]).Expand(Edit(0,"return _prior(ctx, limit, thunk)"),"service"));
        Assert.Throws<InvalidDataException>(()=>plan.Prompt(new Dictionary<string,string>{{"cart.py","\ndef other():"}}));
    }
}
