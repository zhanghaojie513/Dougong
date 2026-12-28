using System.Text.Json;

namespace Dougong.Evolution.Tests;

public class RepositorySymptomsTests
{
    [Fact]
    public void PrefersEditableModuleToBundledDuplicateAndRetainsParaphrasedOperation()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:lib/bundle.js:1:function swap(a,b) {
            abc-lib/bundle.js-2-    return [b,a];
            abc:lib/swap.js:1:export default function swap(a,b) {
            abc-lib/swap.js-2-    return [b,a];
            abc:lib/positions.js:1:function positions(values) {
            abc-lib/positions.js-2-    return values;
            ""","Exchanging positions fails for empty collections.");
        Assert.Contains(sites,s=>s.Path=="lib/swap.js");
        Assert.DoesNotContain(sites,s=>s.Path=="lib/bundle.js");
        Assert.InRange(sites.Length,1,3);
    }

    [Fact]
    public void DistinguishesHashBasedCodeFromAnIndexWithSimilarDocumentation()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:lib/arrange.py:1:def permutation_index(element, items):
            abc-lib/arrange.py-2-    # Generating permutations by element index
            abc-lib/arrange.py-3-    return items.index(element)
            abc:lib/arrange.py:4:def arrangements(items):
            abc-lib/arrange.py-5-    # Yield permutations of elements
            abc-lib/arrange.py-6-    pool = list(set(items))
            ""","Generating permutations of unhashable elements fails.");
        Assert.Equal("arrangements",sites[0].Name);
    }

    [Fact]
    public void MatchesOperationNounOverCallerDescription()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:lib/text.py:1:def camelize(text):
            abc-lib/text.py-2-    # Convert text and preserve the original title
            abc:lib/text.py:4:def titleize(word):
            abc-lib/text.py-5-    # Capitalize words for a title
            ""","Convert text to title case and preserve ordinal suffixes.");
        Assert.Equal("titleize",sites[0].Name);
    }

    [Fact]
    public void PrefersPublicSignatureWithRequestedParameters()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:lib/jobs.py:1:def _render_basic(items, strict):
            abc-lib/jobs.py-2-    return items
            abc:lib/jobs.py:4:def render(items, strict, widths):
            abc-lib/jobs.py-5-    return _render_basic(items, strict)
            ""","Strict rendering with widths fails for uneven columns");
        Assert.Equal("render",sites[0].Name);
    }

    [Fact]
    public void MatchesPythonProtocolInImplementation()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:lib/items.py:1:def reversible(items):
            abc-lib/items.py-2-    return reversed(items)
            abc:lib/items.py:4:def fetch(items):
            abc-lib/items.py-5-    if hasattr(items, '__reversed__'):
            abc-lib/items.py-6-        return reversed(items)
            ""","Reversible items with disabled __reversed__ fail");
        Assert.Equal("fetch",sites[0].Name);
    }

    [Fact]
    public void LocatesByDiagnosticWithoutIdentifierAndExcludesTests()
    {
        var sites=RepositorySymptoms.Locate("""
            abc:tests/fake.py:1:def fake():
            abc-tests/fake.py-2-    raise Exception('missing parcel label')
            abc:lib/order.py:1:def unrelated():
            abc-lib/order.py-2-    return parcel
            abc:lib/delivery.py:3:def dispatch():
            abc-lib/delivery.py-4-    raise Exception('missing parcel label')
            ""","Checkout reports \"missing parcel label\"");
        Assert.Equal("dispatch",Assert.Single(sites).Name);
    }

    [Fact]
    public void RejectsUnrelatedSearch()
    {
        Assert.Throws<InvalidDataException>(()=>RepositorySymptoms.Locate("abc:lib/a.js:1:function normalize(x) {","unpaid invoice"));
    }

    private static RepositoryUpstream Subject(string issue,params RepositoryLesson[] lessons)=>
        new([new("lib/a.js",1,"send")],new Dictionary<string,string>{{"lib/a.js","function send(a,b) {\n  if (a < b) fail();\n}"}},issue,lessons,true);

    [Fact]
    public void SharedVocabularyCannotIntroduceUnrelatedEdits()
    {
        var plan=Subject("Deep copying objects with null prototype and shadowed keys requires identity tracking.",
            new RepositoryLesson(new string('a',40),"Deep clone of enumerable properties must recurse with shared identity tracking, including symbol keys and cycles.","- fail();\n+ symbols();",[false,true],[true,true]));
        Assert.Empty(plan.Evidence);
        Assert.DoesNotContain("symbol",plan.Prompt);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text="@prior"}}})));
    }

    [Fact]
    public void WitnessedAdviceRequiresMatchingRemovedCodeAndNeverInsertsPatch()
    {
        const string issue="Checkout parcel validation missing label";
        var lesson=new RepositoryLesson(new string('a',40),"Missing parcel label","- if (a < b) fail();\n+ oldSolution();",[false,true],[true,true]);
        var plan=Subject(issue,lesson);
        Assert.Single(plan.Evidence);
        Assert.DoesNotContain("oldSolution",plan.Prompt);
        Assert.Empty(Subject(issue,lesson with {Change="- fail();\n+ oldSolution();"}).Evidence);
        Assert.Empty(Subject(issue,lesson with {Change="- unrelated();\n+ oldSolution();"}).Evidence);
        Assert.Empty(Subject(issue,lesson with {After=[false,true]}).Evidence);
        var range=Assert.Single(plan.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text="  if (b < a) fail();"}}})));
        Assert.Equal("  if (b < a) fail();",range.Text);
    }
    [Fact]
    public void ReusesFailureShapeOnlyWithIndependentTopicAgreement()
    {
        var lesson=new RepositoryLesson(new string('b',40),"Invalid argument must throw TypeError, not return an error object.",
            "- return new TypeError('Invalid amount')\n+ throw new TypeError('Invalid amount')",[false,true],[true,true]);
        RepositoryUpstream Query(string issue)=>new([new("app/charge.js",1,"charge")],
            new Dictionary<string,string>{{"app/charge.js","function charge(x) {\n  return new TypeError('Missing currency')\n}"}},issue,[lesson],true);
        var plan=Query("Invalid arguments should throw a TypeError on payment");
        Assert.Single(plan.Evidence);
        Assert.DoesNotContain("Invalid amount",plan.Prompt);
        Assert.Empty(Query("Handle duplicate payment receipts").Evidence);
    }
    [Fact]
    public void RepeatedFailureShapeUnderDifferentGuardsCannotAuthorizeAdvice()
    {
        var lesson=new RepositoryLesson(new string('c',40),"Invalid argument must throw TypeError, not return an error object.",
            "- return new TypeError('Invalid amount')\n+ throw new TypeError('Invalid amount')",[false,true],[true,true]);
        const string source="""
            function charge(x) {
              if (typeof x !== 'number') {
                return new TypeError('Missing amount')
              }
              if (x < 0) {
                return new TypeError('Amount is negative')
              }
              return x
            }
            """;
        var plan=new RepositoryUpstream([new("app/charge.js",1,"charge")],
            new Dictionary<string,string>{{"app/charge.js",source}},
            "Invalid arguments should throw TypeError. Allow negative amounts.",[lesson],true);
        Assert.Empty(plan.Evidence);
        Assert.DoesNotContain("Invalid amount",plan.Prompt);
    }

    [Fact]
    public void DomainAndInflectedVerbDisambiguateOperations()
    {
        const string index="abc:lib/lists/encode.py:1:def encode_v2(a):\nabc:lib/strings/encode.py:1:def encode(s):";
        Assert.Equal("lib/strings/encode.py",RepositorySymptoms.Locate(index,"Encoding a string loses characters.")[0].Path);
    }

    [Fact]
    public void ComposedCallsLocateAnUnrelatedAlias()
    {
        const string index="abc:lib/util.py:1:def foo(xs):\nabc-lib/util.py-2-    return sorted(list(enumerate(xs)))\nabc:lib/util.py:3:def bar(xs):\nabc-lib/util.py-4-    return sorted(xs)";
        Assert.Equal("foo",RepositorySymptoms.Locate(index,"Sorted enumeration raises an error.")[0].Name);
    }
    [Fact]
    public void PreservedDispatchArmIsVisibleButCannotBeEdited()
    {
        var plan=new RepositoryUpstream([new("src/p.js",1,"choose")],
            new Dictionary<string,string>{{"src/p.js","function choose(x) {\n  switch(x) {\n    case 'Cash': return 1;\n    case 'Credit': return 2;\n  }\n}"}},
            "Fix credit processing. Keep cash unchanged.",[],true);
        Assert.Contains("Read only |",plan.Prompt);
        Assert.DoesNotContain(3,plan.Shown["src/p.js"]);
        Assert.Contains(4,plan.Shown["src/p.js"]);
    }
}
