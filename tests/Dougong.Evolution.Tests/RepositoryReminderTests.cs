using Site=Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryReminderTests
{
    private const string Clamp="class Schedule:\n    def __init__(self, retry_limit):\n        self.limit = max(int(retry_limit), 1)";
    private const string Setter="""
        class Options:
            def write(self, key: str, n: int):
                self[Field(key)] = Number(n)
            def setup(cls):
                def field(key):
                    return property(
                        lambda self: self.get(key),
                        lambda self, v: self.write(key, v),
                    )
                cls.num_pages = field("Pages")
        """;

    private static RepositoryUpstream View(string issue,params (string name,string code)[] sources)
    {
        var files=sources.Select((s,i)=>(path:$"p{i}.py",s.code)).ToDictionary(s=>s.path,s=>s.code);
        var sites=sources.Select((s,i)=>new Site($"p{i}.py",1,s.name)).ToArray();
        RepositoryLesson lesson=new("a","old","+    if n < 0:\n+        raise ValueError()",[false,true],[true,true]);
        RepositorySemanticIndex index=new("test",new()
        {
            [RepositorySemanticIndex.Key(issue)]=[1,0],
            [RepositorySemanticIndex.Key("old")]=[1,0]
        });
        return new(sites,files,issue,[lesson],true,index,[]);
    }

    [Fact]
    public void PreferOperationWithNamedArgumentOverOrdinaryNoun()
    {
        var operation=("render","def render(height):\n    return str(height)");
        var noun=("height","def height(text):\n    return len(text)");
        var q="Render must raise ValueError for negative height.";
        Assert.Equal("render",View(q,noun,operation).TargetDecision!.Site!.Name);
        Assert.Equal("height",View("In `height`, "+q,noun,operation).TargetDecision!.Site!.Name);
    }

    [Fact]
    public void EmptyErrorClassCannotCaptureAClampReminder()
    {
        var view=View("Schedule must raise ValueError for negative retry limit.",("ScheduleError","class ScheduleError(Exception):\n    pass"),("Schedule",Clamp));
        Assert.Equal("Schedule",view.TargetDecision!.Site!.Name);
        Assert.True(Assert.Single(view.Matches).AdvisoryOnly);
        Assert.Contains("clamping",view.Reminder);
        Assert.Null(view.Suggestion);
    }

    [Theory]
    [InlineData("Schedule must raise ValueError for negative duration.")]
    [InlineData("Schedule must not raise ValueError for negative retry limit.")]
    [InlineData("Schedule should allow negative retry limit. Raise ValueError for bad input.")]
    public void NoUnrelatedOrNegatedReminder(string issue)
        => Assert.Empty(View(issue,("Schedule",Clamp)).Evidence);

    [Fact]
    public void KeyedWriteRequiresLinkedField()
    {
        const string issue="Options must raise ValueError for negative page counts.";
        var view=View(issue,("Options",Setter));
        Assert.True(Assert.Single(view.Matches).AdvisoryOnly);
        Assert.Contains("keyed write",view.Reminder);
        Assert.Null(view.Suggestion);
        Assert.Empty(View(issue,("Options",Setter.Replace("self.write","self.other"))).Evidence);
        Assert.Empty(View(issue,("Options",Setter.Replace("num_pages","num_rows"))).Evidence);
    }

    [Theory]
    [InlineData("Schedule should stop raising ValueError for negative retry limit.")]
    [InlineData("Schedule should no longer raise ValueError for negative retry limit.")]
    [InlineData("Schedule currently raises ValueError for negative retry limit. Return zero instead.")]
    [InlineData("Instead of raising ValueError for negative retry limit, return zero.")]
    [InlineData("Schedule must not reject negative retry limit with ValueError.")]
    [InlineData("Schedule should stop rejecting negative retry limit with ValueError.")]
    [InlineData("Schedule should not be raising ValueError for negative retry limit.")]
    [InlineData("Schedule raises ValueError for negative retry limit instead of returning zero.")]
    [InlineData("Schedule raises ValueError for negative retry limit, but should return zero.")]
    [InlineData("Schedule must raise TypeError for negative retry limit and raise ValueError for malformed input.")]
    [InlineData("Schedule must raise TypeError for negative retry limit, not ValueError.")]
    [InlineData("Schedule must raise ValueError for negative retry delay and keep the retry limit unchanged.")]
    [InlineData("Schedule must raise ValueError for negative retry limit only when retry limit is negative, not for zero.",true)]
    public void ConflictingOrGuardedContractsSuppressClampReminder(string issue,bool guarded=false)
        => Assert.Empty(View(issue,("Schedule",guarded?Clamp.Replace("self.limit","if retry_limit < 0:\n            raise ValueError()\n        self.limit"):Clamp)).Evidence);

    [Fact]
    public void AffirmativeCompoundClausesAndLowercaseErrorTermsStillMatch()
    {
        var neg=new RepositoryInvariant("negative","raise ValueError");
        var emp=new RepositoryInvariant("empty","return []");
        Assert.True(neg.Requested("Reject negative retry_limit and raise ValueError."));
        Assert.True(neg.Requested("Reject negative retry_limit, raising ValueError."));
        Assert.True(neg.Requested("Reject negative input_error with ValueError."));
        Assert.True(emp.Requested("Check for empty input and return []."));
        Assert.True(emp.Requested("Handle empty input, returning []."));
        Assert.False(RepositoryInvariant.IsNumericGuarded("        if abs(retry_limit) > 0:","retry_limit"));
        Assert.True(RepositoryInvariant.IsNumericGuarded("        if int(retry_limit) < 0:","retry_limit"));
    }

    [Theory]
    [InlineData("return property(","return tuple(")]
    [InlineData("cls.num_pages = field","cls.num_pages = field")]
    [InlineData("cls.num_pages = field","cls.num_pages = field_other")]
    public void BrokenOrShadowedPropertyFactorySuppressesKeyedWriteReminder(string a,string b)
    {
        var code=Setter.Replace(a,b);
        if(a==b)code=code.Replace("cls.num_pages","def field(key):\n            return 42\n        cls.num_pages");
        Assert.Empty(View("Options must raise ValueError for negative page counts.",("Options",code)).Evidence);
    }

    [Fact]
    public void NestedDeadFactoryConditionalShadowAndNestedClassCannotTriggerReminder()
    {
        var deadNested="""
            class Options:
                def write(self, key: str, n: int):
                    self[Field(key)] = Number(n)
                def setup(cls):
                    def field(key):
                        def unused():
                            return property(
                                lambda self: self.get(key),
                                lambda self, v: self.write(key, v),
                            )
                        return 42
                    cls.num_pages = field("Pages")
            """;
        var condShadow=Setter.Replace("cls.num_pages","if True:\n            field: object = object\n        cls.num_pages");
        var nestedClass="class Outer:\n    class Inner:\n        def __init__(self, retry_limit):\n            self.limit = max(int(retry_limit), 1)";
        Assert.Empty(View("Options must raise ValueError for negative page counts.",("Options",deadNested)).Evidence);
        Assert.Empty(View("Options must raise ValueError for negative page counts.",("Options",condShadow)).Evidence);
        Assert.Empty(View("Outer must raise ValueError for negative retry limit.",("Outer",nestedClass)).Evidence);
    }

    [Theory]
    [InlineData("Fix height(text) to raise ValueError for negative results before Render.")]
    [InlineData("Fix `height(text)` to raise ValueError for negative results before Render.")]
    [InlineData("Function height must raise ValueError for negative results before Render.")]
    [InlineData("height must raise ValueError for negative results without modifying Render.")]
    [InlineData("height must raise ValueError for negative results and leave Render unchanged.")]
    [InlineData("height must raise ValueError for negative height without modifying Render.")]
    [InlineData("Rendering height must raise ValueError for negative height, preserving Render.")]
    public void ExplicitOrProtectedTargetsPreventNounRetargeting(string q)
    {
        var operation=("render","def render(height):\n    return str(height)");
        var noun=("height","def height(text):\n    return int(text)");
        Assert.Equal("height",View(q,noun,operation).TargetDecision!.Site!.Name);
    }

    [Fact]
    public void PreservedSiblingAndNounEchoSiblingCannotStealTarget()
    {
        Assert.Empty(View("Limit must raise ValueError for negative retry limit, preserving schedule.",
            ("Limit","class Limit:\n    pass"),("Schedule",Clamp)).Evidence);
        Assert.Equal("height",View("height must raise ValueError when height is negative.",
            ("height","def height(text):\n    return int(text)"),
            ("set_height","def set_height(height):\n    return height + 1")).TargetDecision!.Site!.Name);
    }

    [Fact]
    public void ProsePluralsAndExampleCallsDoNotLockOrConflictBoundaries()
    {
        Site[] sites=[new("a.py",1,"height"),new("b.py",1,"render")];
        var files=new Dictionary<string,string>{{"a.py","def height(x):\n    return x"},{"b.py","def render(height):\n    return height"}};
        Assert.Equal("single-choice",RepositoryEditBoundary.Resolve("Render must raise ValueError for negative height(s).",sites,files).Mode);
        Assert.Equal("single-choice",RepositoryEditBoundary.Resolve("Ensure `height(-1) == render(0)`.",sites,files).Mode);
        Assert.Equal("height",Assert.Single(RepositoryEditBoundary.Resolve("Update `height` to raise ValueError for negative inputs, preserving `height(0)`.",sites,files).Allowed).Name);
        Assert.Equal("height",Assert.Single(RepositoryEditBoundary.Resolve("Fix `height` to raise ValueError for negative values, preserving valid height(s).",sites,files).Allowed).Name);
        Assert.Equal("single-choice",RepositoryEditBoundary.Resolve("Fix height to raise ValueError for negative inputs, preserving height(n) for positive n.",sites,files).Mode);
    }
}
