using System.Text.Json;

namespace Dougong.Evolution.Tests;

public class RepositoryUpstreamTests
{
    private const string Index="""
        rev:app/price.py:1:def gross(net):
        rev:app/price.py:4:def total(lines):
        rev:unrelated.py:1:def total(count):
        rev:app/tax.js:1:export function rate(x) {
        rev:tests/example.py:1:def total(x):
        rev:app/tests/sample.js:1:const rate = function(x) {
        """;
    [Fact]
    public void IdentifiesRelatedProductionSymbolsAcrossLanguages()
    {
        var sites=RepositoryUpstream.Locate(Index,"gross total rate");
        Assert.Equal(new[]{"app/price.py","app/price.py","app/tax.js"},sites.Select(s=>s.Path));
        Assert.Throws<InvalidDataException>(()=>RepositoryUpstream.Locate(Index,"totals"));
    }

    [Fact]
    public void OnlyWitnessedHistoryCanBindAnErrorEdit()
    {
        var sites=RepositoryUpstream.Locate(Index,"rate");
        var files=new Dictionary<string,string>{{"app/tax.js","export function rate(x) {\n  return new TypeError('tax')\n}\nconst unrelated = 1"}};
        var history=new RepositoryLesson(new string('a',40),"Invalid inputs",
            "-  return new TypeError('old')\n+  throw new TypeError('old')",[true,false],[true,true]);
        var edit=JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text="@prior"}}});
        RepositoryUpstream Make(params RepositoryLesson[] h)=>new(sites,files,"rate must throw TypeError",h);
        Assert.Throws<InvalidDataException>(()=>Make().Expand(edit));
        Assert.Throws<InvalidDataException>(()=>Make(history with {Before=[true,true]}).Expand(edit));
        var warm=Make(history);
        Assert.Equal(history.Commit,Assert.Single(warm.Evidence));
        Assert.Equal("  throw new TypeError('tax')",Assert.Single(warm.Expand(edit)).Text);
        Assert.DoesNotContain("unrelated",warm.Prompt);
        Assert.Throws<InvalidDataException>(()=>warm.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=4,text=""}}})));
    }

    [Fact]
    public void LanguageHintResolvesAnAmbiguousExport()
    {
        const string candidates="x:lib.py:1:def mean(xs):\nx:lib.js:3:const mean = (xs) => {";
        Assert.Equal("lib.js",Assert.Single(RepositoryUpstream.Locate(candidates,"JS mean fails")).Path);
        Assert.Equal("lib.py",Assert.Single(RepositoryUpstream.Locate(candidates,"Python mean fails")).Path);
    }

    [Fact]
    public void RepeatedGuardPatternPreservesBothBodiesAndDocumentation()
    {
        const string source="def first(x):\n    \"\"\"Help\"\"\"\n    return x\ndef second(x):\n    return x*2";
        var sites=new RepositoryUpstream.Site[]{new("a.py",1,"first"),new("a.py",4,"second")};
        var h=new RepositoryLesson(new string('a',40),"guard","+    if not values:\n+        return -1",[true,false],[true,true]);
        RepositoryUpstream Make(params RepositoryLesson[] hs)=>new(sites,new Dictionary<string,string>{{"a.py",source}},"first and second raise for invalid x",hs);
        Assert.False(Make(h,h).EntryMode);
        var plan=Make(h,h with {Commit=new string('b',40)});
        Assert.True(plan.EntryMode);
        var edits=plan.Expand(JsonSerializer.SerializeToElement(new {guard1=new[]{new {condition="x < 0",action="raise ValueError()"}}}));
        Assert.Equal(new[]{3,5},edits.Select(x=>x.Start));
        Assert.EndsWith("    return x*2",edits[1].Text);
        Assert.StartsWith("    if x < 0:\n        raise ValueError()",edits[0].Text);
    }

    private static RepositoryLesson[] Guards() => new[]{'a','b'}.Select(c=>new RepositoryLesson(
        new string(c,40),"guard","+    if not items:\n+        return []",[true,false],[true,true])).ToArray();

    [Fact]
    public void SharedConditionBindsOnlyCurrentParameters()
    {
        var files=new Dictionary<string,string>{{"shape.py","def surface(radius):\n    return radius**2\ndef area(x, y):\n    return x*y"}};
        var plan=new RepositoryUpstream([new("shape.py",1,"surface"),new("shape.py",3,"area")],files,
            "Raise ValueError if any argument is negative.",Guards());
        var edits=plan.Expand(JsonSerializer.SerializeToElement(new {guard1=new[]{new {condition="operand < 0",action="raise ValueError()"}}}));
        Assert.StartsWith("    if (radius < 0):",edits[0].Text);
        Assert.StartsWith("    if (x < 0) or (y < 0):",edits[1].Text);
        Assert.Throws<InvalidDataException>(()=>plan.Expand(JsonSerializer.SerializeToElement(new {guard1=new[]{new {condition="x < 0",action="raise ValueError()"}}})));
    }

    [Fact]
    public void DifferentSignaturesInOneModuleDoNotShareGuards()
    {
        var files=new Dictionary<string,string>{{"lib.py","def first(items):\n    return items[0]\ndef last(items, end):\n    return items[end]"}};
        var plan=new RepositoryUpstream([new("lib.py",1,"first"),new("lib.py",3,"last")],files,
            "Reject empty sequences.",Guards());
        Assert.True(plan.Schema.GetProperty("properties").TryGetProperty("guard2",out _));
        var sites=RepositoryUpstream.Locate("x:r.js:1:var wrap = _curry1(function wrap(fn) {\nx:r.js:2:var length = 3;","JS wrap length");
        Assert.Equal("wrap",Assert.Single(sites).Name);
    }

    [Fact]
    public void SharedGuardPrecedesSpecializedGuardsAtOneAnchor()
    {
        var files=new Dictionary<string,string>{{"a.py","def pick(xs):\n    return xs[0]"},{"b.py","def pick(xs, i):\n    return xs[i]"}};
        var plan=new RepositoryUpstream([new("a.py",1,"pick"),new("b.py",1,"pick")],files,"Reject invalid inputs.",Guards());
        var edits=plan.Expand(JsonSerializer.SerializeToElement(new {
            guard1=new[]{new {condition="not xs",action="raise ValueError()"}},guard2=Array.Empty<object>(),
            guard3=new[]{new {condition="i < 0",action="raise IndexError()"}}}));
        Assert.Equal(2,edits.Length);
        Assert.Equal("    if not xs:\n        raise ValueError()\n    if i < 0:\n        raise IndexError()\n    return xs[i]",edits[1].Text);
    }

    [Fact]
    public void ContiguousRangesCannotDeleteUnshownLines()
    {
        var files=new Dictionary<string,string>{{"a.py","def pick(x):\n    a=x\n    b=a\n    # retain\n    return b"}};
        var plan=new RepositoryUpstream([new("a.py",1,"pick")],files,"pick",[]);
        RepositoryRange Edit(string original)=>Assert.Single(plan.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,original,text="    b=x  \r\n    b+=1  \n"}}})));
        Assert.Equal("    b=x\n    b+=1",Edit("a=x\nb=a").Text);
        Assert.Throws<InvalidDataException>(()=>Edit("a=x\nb=a\nreturn b"));
        Assert.Throws<InvalidDataException>(()=>Edit("other"));
    }

    [Fact]
    public void QualifiedModuleMustContainAllReportedNames()
    {
        var sites=RepositoryUpstream.Locate("x:a.py:1:def pick_one(x):\nx:b.py:1:def pick_one(x):","pick_one in b");
        Assert.Equal("b.py",Assert.Single(sites).Path);
    }

    [Fact]
    public void ReceiverHistoryNeedsBothAWitnessAndAnAccess()
    {
        var files=new Dictionary<string,string>{{"a.js","function get(x) {\n  return x[0];\n}"}};
        var h=new RepositoryLesson(new string('a',40),"fallback","+  data = data || {};",[false,true],[true,true]);
        RepositoryUpstream Plan(RepositoryLesson lesson)=>new([new("a.js",1,"get")],files,"get fails for null",[lesson]);
        Assert.Single(Plan(h).Evidence);
        Assert.Empty(Plan(h with {After=[true,false]}).Evidence);
        Assert.Empty(Plan(h with {Change="+  data = other || {};"}).Evidence);
    }

    [Fact]
    public void FollowsRelativeReturnDelegateWithoutUnrelatedHomonyms()
    {
        const string index="r:app/lib/compute.js:3:export default function compute(v) {\nr:other/compute.js:1:export default function compute(v) {";
        var files=new Dictionary<string,string>{{"app/main.js","import compute from './lib/compute.js';\nexport function total(v) {\n  return compute(v);\n}"}};
        var sites=RepositoryUpstream.IncludeDelegates(index,[new("app/main.js",2,"total")],files);
        Assert.Equal(new[]{"app/main.js","app/lib/compute.js"},sites.Select(x=>x.Path));
        files["app/main.js"]=files["app/main.js"].Replace("./lib/","../other/");
        Assert.Single(RepositoryUpstream.IncludeDelegates(index,[sites[0]],files));
    }

    [Fact]
    public void MixedLanguageRepairRetainsBodyEdits()
    {
        var files=new Dictionary<string,string>{{"cost.py","def charge(price):\n    return price"},{"tax.js","function tax(n) {\n  return n;\n}"}};
        var plan=new RepositoryUpstream([new("cost.py",1,"charge"),new("tax.js",1,"tax")],files,
            "Reject negative prices and correct the tax calculation.",Guards());
        Assert.False(plan.EntryMode);
    }

    [Fact]
    public void ConditionalDelegateIsResolvedAndImportsAreReadOnly()
    {
        var files=new Dictionary<string,string>{{"view.js","import helper from './helper.js';\nfunction view(x) {\n  return x ? x : helper(x);\n}"}};
        var sites=RepositoryUpstream.IncludeDelegates("r:helper.js:1:export default function helper(x) {",[new("view.js",2,"view")],files);
        Assert.Equal("helper.js",sites[1].Path);
        files["helper.js"]="export default function helper(x) {\n  return x;\n}";
        var plan=new RepositoryUpstream(sites,files,"JS view",[]);
        Assert.Contains("Module-local imports (read-only): helper",plan.Prompt);
        Assert.DoesNotContain(1,plan.Shown["view.js"]);
    }

    [Fact]
    public void ConsumptionLessonRequiresPositiveAndNegativeEvidence()
    {
        var files=new Dictionary<string,string>{{"m.js","function match(x) {\n  return x;\n}"}};
        var h=new RepositoryLesson(new string('b',40),"consume","+  slots.append(index)\n+  slots.popleft()",[true,false],[true,true]);
        RepositoryUpstream Plan(RepositoryLesson history)=>new([new("m.js",1,"match")],files,"Respect multiplicity.",[history]);
        Assert.Single(Plan(h).Evidence);
        Assert.Empty(Plan(h with {Before=[true,true]}).Evidence);
        Assert.Empty(Plan(h with {After=[false,true]}).Evidence);
    }

    [Fact]
    public void WhitespaceTolerantAnchorsRequireUniqueVisibleCode()
    {
        RepositoryUpstream Plan(string gap,string tail="")=>new([new("x.py",1,"calc")],
            new Dictionary<string,string>{{"x.py","def calc(x):\n    a=x\n"+gap+"    b=a\n    return b"+tail}},"calc",[]);
        var edit=JsonSerializer.SerializeToElement(new {edits=new[]{new {line=1,original="a=x\n\nb=a",text="    b=x"}}});
        var range=Assert.Single(Plan("\n").Expand(edit));
        Assert.Equal((2,4),(range.Start,range.End));
        Assert.Throws<InvalidDataException>(()=>Plan("    # retain\n").Expand(edit));
        Assert.Throws<InvalidDataException>(()=>Plan("\n","\n    a=x\n    b=a").Expand(edit));
    }

    [Fact]
    public void LinkedChangesRequireEveryContextAndABehaviorWitness()
    {
        const string code="function build(items) {\n  let a=0;\n  let b=0;\n  walk(items);\n  visit(items);\n  finish();\n  return a;\n}";
        const string patch="@@ -1,3 +1,4 @@\n function build(items) {\n   let a=0;\n+  let pending=false;\n   let b=0;\n@@ -6,3 +7,3 @@\n   finish();\n-  return a;\n+  return pending ? b : a;\n }";
        var h=new RepositoryLesson(new string('c',40),"Pending slots during assembly",patch,[false,true],[true,true]);
        RepositoryUpstream Plan(string src,RepositoryLesson lesson)=>new([new("x.js",1,"build")],
            new Dictionary<string,string>{{"x.js",src}},"Pending slots in build",[lesson]);
        var edit=JsonSerializer.SerializeToElement(new {edits=new[]{new {line=1,text="@bundle"}}});
        var ranges=Plan(code,h).Expand(edit);
        Assert.Equal(2,ranges.Length);
        Assert.Contains("let pending",ranges[0].Text);
        Assert.Contains("return pending",ranges[1].Text);
        Assert.Throws<InvalidDataException>(()=>Plan(code.Replace("finish();","changed();"),h).Expand(edit));
        Assert.Throws<InvalidDataException>(()=>Plan(code,h with {Before=[false,false]}).Expand(edit));
        Assert.Empty(Plan(code,h with {Summary="Unrelated case"}).Evidence);
    }

    [Fact]
    public void MatrixQualifierSelectsRelevantClass()
    {
        const string index="r:matrix/graph_islands.py:4:class Matrix:\nr:lib/linear.py:1:class Matrix:";
        Assert.Equal("matrix/graph_islands.py",Assert.Single(RepositoryUpstream.Locate(index,"Python Matrix island traversal")).Path);
    }

    [Fact]
    public void RelatedSingleLineChangeIsDataAndCannotAuthorizeEdits()
    {
        const string code="def sort_items(items):\n    if items[left] > items[right]:\n        swap(items)";
        var lesson=new RepositoryLesson(new string('e',40),"Strict ordering for comparable items",
            "@@ -1 +1 @@\n-    if items[left] > items[right]:\n+    if items[right] < items[left]:\n",[false,true],[true,true]);
        RepositoryUpstream Plan(RepositoryLesson h)=>new([new("x.py",1,"sort_items")],
            new Dictionary<string,string>{{"x.py",code}},"Strict ordering for comparable items in sort_items",[h]);
        Assert.Contains("Witnessed local delta",Plan(lesson).Prompt);
        Assert.DoesNotContain("Witnessed local delta",Plan(lesson with {After=[false,true]}).Prompt);
        var edit=JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text="@bundle"}}});
        Assert.Throws<InvalidDataException>(()=>Plan(lesson).Expand(edit));
    }
    [Fact]
    public void OrderReviewKeepsTiesAndOnlyReconcilesTheSameOperands()
    {
        const string code="def ordered(items):\n    if items[i] <= items[j]:\n        return True";
        string Repair(string issue,string proposal)
        {
            var plan=new RepositoryUpstream([new("x.py",1,"ordered")],new Dictionary<string,string>{{"x.py",code}},issue,[]);
            return Assert.Single(plan.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text=proposal}}}))).Text;
        }
        const string issue="Use only strict less-than to compare items";
        const string reversed="    if not items[i] < items[j]:";
        const string unrelated="    if not items[i] < other[j]:";
        Assert.Equal("    if not (items[j] < items[i]):",Repair(issue,reversed));
        Assert.Equal(unrelated,Repair(issue,unrelated));
        Assert.Equal(reversed,Repair("Change the ordering",reversed));
        Assert.Equal(reversed,Repair(issue+" in partial orders",reversed));
    }

    [Fact]
    public void DiscoveryIncludesSecondLevelCallsButExcludesUnreferencedHelpers()
    {
        const string code="def unrelated(x):\n    return 0\ndef leaf(x):\n    return x+1\ndef middle(x):\n    return leaf(x)\ndef entry(x):\n    return middle(x)";
        var plan=new RepositoryUpstream([new("module.py",7,"entry")],
            new Dictionary<string,string>{{"module.py",code}},"Python entry computes the wrong value",[]);
        Assert.Contains("return x+1",plan.Prompt);
        Assert.DoesNotContain("def unrelated",plan.Prompt);
        Assert.DoesNotContain(1,plan.Shown["module.py"]);
    }

    [Fact]
    public void SharedApiAndUnchangedSourceDoNotProveTheSameFailure()
    {
        const string code="function copy(value) {\n  const result = {};\n  return result;\n}";
        var history=new RepositoryLesson(new string('f',40),"copy result should include symbol keys",
            "@@ -1,3 +1,3 @@\n function copy(value) {\n-  const result = {};\n+  const result = copySymbols(value);\n   return result;",[false,true],[true,true]);
        var plan=new RepositoryUpstream([new("copy.js",1,"copy")],new Dictionary<string,string>{{"copy.js",code}},
            "JS copy result loses the original prototype",[history]);
        Assert.Empty(plan.Evidence);
        Assert.DoesNotContain("@bundle",plan.Prompt);
    }

    [Fact]
    public void PreferRelatedDeclarationsOverAnIsolatedFileNameMatch()
    {
        const string index="r:lib/main.py:1:def run_fast[T](items):\nr:lib/main.py:5:def run_slow[T](items):\nr:lib/run_slow.py:1:def run_slow(items):";
        var sites=RepositoryUpstream.Locate(index,"Python run_fast and run_slow support only less-than");
        Assert.Equal(2,sites.Length);
        Assert.All(sites,s=>Assert.Equal("lib/main.py",s.Path));
        const string code="def run_fast[T](items):\n    if items[j] > items[k]:\n        swap()\n\ndef run_slow[T](items):\n    if items[x] > items[y]:\n        swap()";
        var plan=new RepositoryUpstream(sites,new Dictionary<string,string>{{"lib/main.py",code}},"support only less-than",[]);
        var changes=plan.Expand(JsonSerializer.SerializeToElement(new {edits=new[]{new {line=2,text="    if items[k] < items[j]:"}}}));
        Assert.Equal("    if items[y] < items[x]:",changes.Single(e=>e.Start==6).Text);
    }

    [Fact]
    public void ComparatorSignRequiresLocalEvidenceAndUnchangedAlternatives()
    {
        var plan=new RepositoryUpstream([new("pick.js",1,"pick")],
            new Dictionary<string,string>{{"pick.js","function pick(x, y) { return y > x ? y : x; }"}},"JS pick",[]);
        string Rewrite(string text)=>Assert.Single(plan.Expand(JsonSerializer.SerializeToElement(
            new {edits=new[]{new {line=1,text}}}))).Text;
        const string call="function pick(x, y) { return order(x, y) > 0 ? y : x; }";
        const string code=call+"\nfunction order(l, r) { if (l === r) return 0; return l < r ? -1 : 1; }";
        Assert.Equal(call,Rewrite(call));
        Assert.Contains("order(x, y) < 0",Rewrite(code));
        var different=code.Replace("? y : x","? x : y");
        Assert.Equal(different,Rewrite(different));
    }
}
