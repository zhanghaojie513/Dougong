namespace Dougong.Evolution.Tests;

public class RepositoryJavaScriptReviewTests
{
    private const string Original="""
        Account.prototype.total = function(items) {
          const amounts = items.map(x=>x.price);
          return amounts.reduce((a,b)=>a+b,0);
        };
        """;

    [Fact]
    public void RejectsStubEvenWhenTheLiteralHasAComment()
    {
        Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(Original,"""
            Account.prototype.total = function(items) {
              // Temporary fallback
              return 0;
            };
            """));
    }

    [Fact]
    public void RejectsRemovedBindingWhenTheConsumerIsStillPresent()
    {
        Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(Original,
            Original.Replace("const amounts = items.map(x=>x.price);","")));
    }

    [Fact]
    public void ChecksAllEditsTogether()
    {
        RepositoryJavaScriptReview.Validate(Original,Original.Replace("amounts","costs"));
        RepositoryJavaScriptReview.Validate(Original,Original.Replace("x.price","x.net"));
        Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(Original,Original+"}"));
    }

    [Fact]
    public void SearchUsesAnAbbreviatedTermOnlyWithAnExactCompanion()
    {
        const string index="""
            abc:app/a.js:1:function invoiceAmt(row) {
            abc:app/b.js:1:function amounts(row) {
            abc:app/c.js:1:function amt(row) {
            """;
        var result=RepositorySymptoms.Locate(index,"Invoice amount calculation");
        Assert.Equal("invoiceAmt",result[0].Name);
        Assert.DoesNotContain(result,r=>r.Name=="amt");
    }

    [Fact]
    public void TypeTagCannotReplaceContentTraversal()
    {
        const string source="function describe(data) { let out=[]; for(const x of data) out.push(x.name); return out.join(); }";
        foreach(var result in new[]{"typeof data","Object.prototype.toString.call(data)"})
            Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(source,
                "function describe(data) { return "+result+"; }"));
        RepositoryJavaScriptReview.Validate(source,"function describe(data) { return data.map(x=>x.name).join(); }");
    }
}
