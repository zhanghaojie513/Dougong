namespace Dougong.Evolution.Tests;

public class RepositoryRepairContextTests
{
    [Fact]
    public void FindsCallerBeyondMultilineParametersAndKeepsDistinctSourceLines()
    {
        const string index="""
            abc:lib/settings.py:1:def currency_separator():
            abc-lib/settings.py-2-    return "."
            abc:lib/format.py:1:def render(
            abc-lib/format.py-2-    amount,
            abc-lib/format.py-3-    precision: int | None = None,
            abc-lib/format.py-4-) -> str:
            abc-lib/format.py-5-    # Currency formatting with optional precision
            abc-lib/format.py-6-    sep = currency_separator()
            abc-lib/format.py-7-    if precision:
            abc-lib/format.py-8-        return round(amount, precision)
            """;
        var sites=RepositorySymptoms.Locate(index,"Currency separator formatting ignores zero precision.");
        Assert.Contains(sites,s=>s.Name=="render" && s.Line==1);
        Assert.Equal(sites.Length,sites.Distinct().Count());
    }

    [Fact]
    public void ResolvesCompoundClassAndAbbreviatedOperation()
    {
        const string index="""
            abc:lib/maps.py:1:class ManyToOne(dict):
            abc-lib/maps.py-2-    pass
            abc:lib/utils.py:1:def diff(*groups):
            abc-lib/utils.py-2-    # Items differing between sequences
            abc:lib/utils.py:4:def compare(items):
            abc-lib/utils.py-5-    # Comparing items
            """;
        Assert.Equal("ManyToOne",RepositorySymptoms.Locate(index,"Updating a many-to-one mapping fails.")[0].Name);
        Assert.Contains(RepositorySymptoms.Locate(index,"Comparing sequences for differences fails."),s=>s.Name=="diff");
    }

    [Fact]
    public void IteratorAdviceNeedsWitnessAndUnprotectedAdvance()
    {
        var lesson=new RepositoryLesson(new string('a',40),"Skip empty groups.",
            "+++ b/other.py\n-    yield buf\n+    if buf:\n+        yield buf",[false,true],[true,true]);
        const string issue="An empty sequence should produce no elements.";
        string[] code=["def scan(xs):","    it = iter(xs)","    head = next(it)","    yield head"];
        Assert.NotNull(RepositoryLessonSearch.Principle(issue,code,[lesson]));
        Assert.Null(RepositoryLessonSearch.Principle(issue,code,[lesson with {After=[true,false]}]));
        Assert.Null(RepositoryLessonSearch.Principle(issue,[..code,"    except StopIteration:"],[lesson]));
        Assert.Null(RepositoryLessonSearch.Principle("Reject an empty sequence.",code,[lesson]));
    }

    [Fact]
    public void CursorReviewPointsToVisibleReadsAndKeepsDocumentationReadOnly()
    {
        var plan=new RepositoryUpstream([new("lib/parser.py",1,"parse")],
            new Dictionary<string,string>{{"lib/parser.py","def parse(data, i):\n    \"\"\"Read a frame.\"\"\"\n    first = data[i]\n    return first + data[i + 1]"}},
            "A truncated frame raises IndexError.",[],true);
        Assert.Contains("Read-only documentation for parse: Read a frame.",plan.LinePrompt);
        Assert.DoesNotContain("|    \"\"\"",plan.LinePrompt);
        var reads=plan.LinePrompt.Split('\n').Where(l=>l.Contains("data[i")).ToArray();
        Assert.Equal(2,reads.Length);
        Assert.Contains("Check each read of data using i at "+string.Join(", ",reads.Select(l=>l.Split('|')[0])),plan.LinePrompt);
    }
}
