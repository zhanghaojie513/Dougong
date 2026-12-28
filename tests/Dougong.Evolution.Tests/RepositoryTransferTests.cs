namespace Dougong.Evolution.Tests;

public class RepositoryTransferTests
{
    [Fact]
    public void ArithmeticWrappingDoesNotCountAsRepair()
    {
        Assert.True(RepositoryExpressionReview.IsCosmetic("return k*(1+a*b/c)", "return k*(\n 1+(a*b)/c\n)"));
        Assert.False(RepositoryExpressionReview.IsCosmetic("return k/(a*b)", "return k/a*b"));
        Assert.False(RepositoryExpressionReview.IsCosmetic("return a+b*c", "return (a+b)*c"));
        Assert.False(RepositoryExpressionReview.IsCosmetic("return 'a b'", "return 'ab'"));
    }

    [Fact]
    public void DuplicateLabelsRejectedWithinASingleSwitch()
    {
        const string code="function run(x){ switch(x){case 'a':return 1; case 'b':return 2;} }";
        RepositoryJavaScriptReview.Validate(code,code+code.Replace("run","other"));
        Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(code,code.Replace("'b'","'a'")));
    }

    [Fact]
    public void MixedAddressesAndDataAreDistinguished()
    {
        RepositoryUpstream Plan(string expr)=>new([new("a.py",1,"save")],
            new Dictionary<string,string>{{"a.py","def save(xs,i):\n    xs[i] = combine(v, "+expr+")"}},
            "Repair the cached total.",[],true);
        Assert.Contains("an address",Plan("i").Prompt);
        Assert.DoesNotContain("an address",Plan("xs[i]").Prompt);
    }

    [Fact]
    public void AnalogyOnlyPrefersAnUnambiguousExtensionOfTheSameInsertion()
    {
        RepositoryLesson first=new(new string('a',40),"Reject negative count",
            "+++ b/rules.py\n@@ -1,0 +2,2 @@\n+    if count < 0:\n+        raise ValueError()",[true,false],[true,true]);
        var both=first with {Commit=new string('b',40),Summary="Reject negative count and skip zero",
            Change=first.Change.Replace("+2,2","+2,4")+"\n+    if count == 0:\n+        return"};
        const string issue="Skip zero and reject negative count";
        static string? Match(params RepositoryLesson[] history)=>
            new RepositoryUpstream([new("repo/rules.py",1,"save")],
                new Dictionary<string,string>{{"repo/rules.py","def save(count):\n    return count"}},
                issue,history,true).Evidence.SingleOrDefault();
        Assert.Equal(both.Commit,Match(first,both));
        Assert.Equal(both.Commit,Match(both,first));
        Assert.Equal(both.Commit,Match(first,both,both));
        Assert.Null(Match(first,both,both with {Commit=new string('c',40)}));
        Assert.Null(Match(first,both with {Summary=both.Summary+" silently"}));
        Assert.Null(Match(first,both with {Summary=first.Summary}));
        Assert.Null(Match(first,both with {Change=both.Change.Replace("ValueError","TypeError")}));
        Assert.Null(Match(first,both with {Change=both.Change+"\n-    run()"}));
    }

    [Fact]
    public void AnalogyRequiresWitnessModuleAndUnambiguousTopic()
    {
        RepositoryLesson lesson=new(new string('a',40),"Missing optional label",
            "+++ b/rules.py\n@@ -2 +2 @@\n-if name:\n+if name is not None:",[true,false],[true,true]);
        RepositoryUpstream Plan(params RepositoryLesson[] history)=>new([new("repo/rules.py",1,"save")],
            new Dictionary<string,string>{{"repo/rules.py","def save(title):\n    return title or 'untitled'"}},
            "Optional label must distinguish empty from absent.",history,true);
        Assert.Contains("if name is not None",Plan(lesson).Prompt);
        Assert.Empty(Plan(lesson,lesson with {Commit=new string('b',40)}).Evidence);
        Assert.Empty(Plan(lesson with {Change=lesson.Change.Replace("rules.py","other.py")}).Evidence);
        Assert.Empty(Plan(lesson with {After=[true,false]}).Evidence);
        Assert.Empty(Plan(lesson with {Summary="Repeated label"}).Evidence);
        Assert.Empty(Plan(lesson with {Summary="Optional label empty token storage"}).Evidence);
    }

    [Fact]
    public void PythonContextDoesNotAttributeNeighboringDocstringsToTheNextDeclaration()
    {
        const string index="""
            abc:lib/common.py:1:def compute(xs):
            abc-lib/common.py-2-    '''Calculate shipping charges'''
            abc:lib/common.py:4:def unused(xs):
            """;
        Assert.Equal("compute",Assert.Single(RepositorySymptoms.Locate(index,"Shipping charges are missing.")).Name);
    }

    [Fact]
    public void CursorAdvancementSeparatesTheOriginalAndCurrentValues()
    {
        const string src="""
            def record(amount, pos):
                values[pos] = amount
                while pos < size:
                    totals[pos] = merge(amount, base, pos)
                    pos = advance(pos)
            """;
        RepositoryUpstream Plan(string code)=>new([new("a.py",1,"record")],
            new Dictionary<string,string>{{"a.py",code}},"Totals after an update can be stale.",[],true);
        Assert.Contains("values[pos] equals amount",Plan(src).Prompt);
        Assert.DoesNotContain("values[pos] equals amount",Plan(src.Replace("pos = advance(pos)","break")).Prompt);
    }

    [Fact]
    public void MultiHunkPrecedentNeedsUniqueSourceOverlap()
    {
        const string source="def convert(records):\n    output = transform(prepare(records * times))\n    return output";
        const string change="+++ b/rules.py\n@@ -2 +2 @@\n-data = transform(prepare(records * times))\n+data = transform(prepare(records)) * times\n@@ -9 +9 @@\n-return other\n+return fallback";
        RepositoryLesson lesson=new(new string('d',40),"Records repeated incorrectly",change,[true,false],[true,true]);
        RepositoryUpstream Plan(string code)=>new([new("repo/rules.py",1,"convert")],
            new Dictionary<string,string>{{"repo/rules.py",code}},"Repeated records have missing fields.",[lesson],true);
        var plan=Plan(source);
        Assert.Single(plan.Evidence);
        Assert.DoesNotContain("fallback",plan.Prompt);
        Assert.Contains("transform(prepare(records)) * times",plan.Prompt);
        Assert.Empty(Plan(source.Replace("records","items").Replace("prepare","read")).Evidence);
    }

    [Fact]
    public void HeadTermsCanSpanModifiers()
    {
        const string index="""
            abc:lib/a.py:1:def balance_even(rows):
            abc-lib/a.py-2-    return len(rows)
            abc:lib/b.py:1:def spread_evenly(rows):
            abc-lib/b.py-2-    return rows
            """;
        var sites=RepositorySymptoms.Locate(index,"Evenly distributing balances should work.");
        Assert.Equal("balance_even",sites[0].Name);
    }

    [Fact]
    public void ReadOnlyNeighbourIsNotReplacedByASpillFromThePriorArm()
    {
        const string first="  case 'sale': return 10;";
        const string second="  case 'refund': return 8;";
        const string code="function price(k) {\n switch(k) {\n"+first+"\n"+second+"\n }\n}";
        var plan=new RepositoryUpstream([new("p.js",1,"price")],new Dictionary<string,string>{{"p.js",code}},
            "Fix sale and preserve refund.",[],true);
        string Expand(string label)=>Assert.Single(plan.Expand(System.Text.Json.JsonSerializer.SerializeToElement(
            new{edits=new[]{new{line=3,end=3,anchor=first,text="  case 'sale': return 4;\n  case '"+label+"': return 2;"}}}))).Text;
        Assert.Equal("  case 'sale': return 4;",Expand("refund"));
        Assert.Contains("exchange",Expand("exchange"));
        Assert.DoesNotContain(4,plan.Shown["p.js"]);
    }

    [Fact]
    public void LongClassDocumentationDoesNotHideLaterMethods()
    {
        var code="class Inventory:\n    \"\"\"\n"+string.Concat(Enumerable.Repeat("    notes\n",165))+
            "    \"\"\"\n    def remaining(self):\n        return self.stock\n\ndef another():\n    return 0";
        var plan=new RepositoryUpstream([new("p.py",1,"Inventory")],new Dictionary<string,string>{{"p.py",code}},
            "Incorrect remaining inventory",[],true);
        Assert.Contains("return self.stock",plan.Prompt);
        Assert.DoesNotContain("notes",plan.Prompt);
        Assert.DoesNotContain("another",plan.Prompt);
    }

    [Fact]
    public void IndexedDataCannotSilentlyBecomeAListOfKeys()
    {
        const string code="function collect(row) { const parts=[]; for (var field in row) { parts.push(row[field]); } return parts; }";
        Assert.Throws<InvalidDataException>(()=>RepositoryJavaScriptReview.Validate(code,code.Replace("row[field]","field")));
        RepositoryJavaScriptReview.Validate(code,code.Replace("row[field]","typeof row[field]"));
    }

    [Fact]
    public void GuardInsertionLeavesTheAdjacentSuiteHeaderInPlace()
    {
        const string source="def process(data):\n    records = iter(data)\n    for item in records:\n        yield item";
        var plan=new RepositoryUpstream([new("p.py",1,"process")],new Dictionary<string,string>{{"p.py",source}},
            "Handle missing data.",[],true);
        var patch=System.Text.Json.JsonSerializer.SerializeToElement(new {edits=new[]{
            new{line=2,end=3,anchor="    records = iter(data)",text="    if data is None: return\n    records = iter(data)"}}});
        Assert.Equal(2,Assert.Single(plan.Expand(patch)).End);
    }

    [Fact]
    public void RelativePositionIsEvidenceWhenDeclarationsDifferOnlyByAPreposition()
    {
        const string index="""
            abc:s.py:1:def partition_before(sequence):
            abc:s.py:2:def partition_after(sequence):
            """;
        var sites=RepositorySymptoms.Locate(index,"Partition after a delimiter.");
        Assert.Equal("partition_after",sites[0].Name);
    }

    [Fact]
    public void ExactInsertionCannotRemoveAnUnquotedNextMethod()
    {
        const string block="        return (\n            self.items\n        )";
        string code="class Store:\n    def values(self):\n"+block+"\n    def add(self, x):\n        self.items.append(x)";
        var plan=new RepositoryUpstream([new("p.py",1,"Store")],new Dictionary<string,string>{{"p.py",code}},
            "Handle a missing collection.",[],true);
        var patch=System.Text.Json.JsonSerializer.SerializeToElement(new {edits=new[]{
            new{line=3,end=6,anchor=block,text="        if not self.items: return []\n"+block}}});
        Assert.Equal(5,Assert.Single(plan.Expand(patch)).End);
        var includingHeader=System.Text.Json.JsonSerializer.SerializeToElement(new {edits=new[]{
            new{line=2,end=5,anchor=block,text="    if not self.items: return []\n"+block}}});
        Assert.Throws<InvalidDataException>(()=>plan.Expand(includingHeader));
        var valid=System.Text.Json.JsonSerializer.SerializeToElement(new {edits=new[]{
            new{line=2,end=5,anchor=block,text="        if not self.items: return []\n"+block}}});
        Assert.Equal(3,Assert.Single(plan.Expand(valid)).Start);
    }

    [Fact]
    public void ExactSignatureLeavesTheDocstringUntouched()
    {
        const string header="def compute(n):";
        RepositoryRange Edit(string gap,string signature,string body)
        {
            var source=header+"\n"+gap+"\n    return n\n";
            var plan=new RepositoryUpstream([new("p.py",1,"compute")],new Dictionary<string,string>{{"p.py",source}},
                "Double the result.",[],true);
            return Assert.Single(plan.Expand(System.Text.Json.JsonSerializer.SerializeToElement(new {edits=new[]{
                new{line=1,end=2,anchor=header,text=signature+"\n"+body}}})));
        }
        const string doc="    \"\"\"Public explanation.\"\"\"";
        const string code="    return n*2";
        Assert.Equal(new RepositoryRange("p.py",3,3,code),Edit(doc,header,code));
        Assert.Throws<InvalidDataException>(()=>Edit(doc,header,"escape()"));
        Assert.Throws<InvalidDataException>(()=>Edit(doc,"def compute(n,extra):",code));
        Assert.Throws<InvalidDataException>(()=>Edit(doc+"\n    # independent note",header,code));
    }

    [Fact]
    public void DocumentedAnnotationAndCommentedReturnAreIndependentEdits()
    {
        const string header="def compute(n) -> list[int]:";
        const string source=header+"\n    \"\"\"Public.\"\"\"\n    v = n\n    # Keep\n    return [v]";
        var plan=new RepositoryUpstream([new("p.py",1,"compute")],new Dictionary<string,string>{{"p.py",source}},
            "Use floating point values.",[],true);
        RepositoryRange[] Edit(string text)=>plan.Expand(System.Text.Json.JsonSerializer.SerializeToElement(
            new {edits=new[]{new{line=1,end=3,anchor=header,text}}}));
        var edits=Edit("def compute(n) -> list[float]:\n    v = float(n)\n    return [v]");
        Assert.Equal(new[]{1,3,5},edits.Select(e=>e.Start).Order());
        Assert.All(edits,e=>Assert.Equal(e.Start,e.End));
        Assert.Throws<InvalidDataException>(()=>Edit(header+"\n    return [n]\n    return [n]"));
        Assert.Throws<InvalidDataException>(()=>Edit(header+"\n    v = n\nreturn [v]"));
        Assert.Throws<InvalidDataException>(()=>Edit("def compute(n) -> run():\n    v = n\n    return [v]"));
    }

    [Fact]
    public void CrossModuleAdviceRequiresWitnessedGuardAndCurrentRisk()
    {
        RepositoryLesson h=new(new string('a',40),"Handle missing batches",
            "+++ b/old.py\n@@ -3,0 +4,2 @@\n+    if not old_items:\n+        return []",[true,false],[true,true]);
        RepositoryUpstream Plan(string issue,string body,params RepositoryLesson[] history)=>
            new([new("other/file.py",1,"convert")],new Dictionary<string,string>{{"other/file.py","def convert(xs):\n    "+body}},
                issue,history,true);
        const string issue="Return an empty list when the input is empty.";
        const string risk="return [xs[0]]";
        var plan=Plan(issue,risk,h);
        Assert.Equal(h.Commit,Assert.Single(plan.Evidence));
        Assert.DoesNotContain("old_items",plan.Prompt);
        Assert.Empty(Plan(issue,risk,h,h with {Commit=new string('b',40)}).Evidence);
        Assert.Empty(Plan(issue,risk,h with {After=[true,false]}).Evidence);
        Assert.Empty(Plan(issue,"return list(xs)",h).Evidence);
        Assert.Empty(Plan("Reject empty input with ValueError.",risk,h).Evidence);
    }

    [Theory]
    [InlineData("Return an empty string for empty strings","def rate(k: str):\n    return k[0].lower()", "+    if not items:\n+        return []","Guard the first or last index")]
    [InlineData("Empty sequences fail at the last position","def rate(k):\n    return k[-1]", "+    if not items:\n+        return []","Guard the first or last index")]
    [InlineData("Optional zero argument treated as missing","def rate(k=None):\n    if k:\n        return k", "-    x = old or default\n+    x = default if old is None else old","Distinguish omission")]
    [InlineData("Check integer type before negative comparisons","def rate(k):\n    if k < 0:\n        return 2", "-    if old < 0:\n+    if not isinstance(old, int) or old < 0:","Check type before")]
    [InlineData("Throw TypeError on invalid arguments","function rate(k) {\n  return typeof k;\n}", "-  return new TypeError('old')\n+  throw new TypeError('old')","Returning an error")]
    [InlineData("Separator removes empty fields","def rate(k):\n    return k.strip(',')", "-    if ch == old:\n+        pos += sep_length\n+    parts.append(s[pos:])","Track separator")]
    public void TransferChecksSymptomAndPatch(string issue,string code,string delta,string advice)
    {
        var path=code.StartsWith("def ")?"repo/a.py":"repo/a.js";
        RepositoryLesson h=new(new string('c',40),"Archived repair",
            "+++ b/unrelated.py\n@@ -3 +3 @@\n"+delta,[true,false],[true,true]);
        RepositoryUpstream Plan(string problem,RepositoryLesson lesson)=>new([new(path,1,"rate")],
            new Dictionary<string,string>{{path,code}},problem,[lesson],true);
        var plan=Plan(issue,h);
        Assert.Equal(h.Commit,Assert.Single(plan.Evidence));
        Assert.Contains(advice,plan.Prompt);
        Assert.Empty(Plan("Wrong rounding",h).Evidence);
        Assert.Empty(Plan(issue,h with {Change="+++ b/unrelated.py\n@@ -3 +3 @@\n+    return 0"}).Evidence);
    }
}
