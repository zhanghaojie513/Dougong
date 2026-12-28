namespace Dougong.Evolution.Tests;

public sealed class RepositoryStrategyTests
{
    private const string Negative="+    if n < 0:\n+        raise ValueError('historical data')";
    private const string Empty="+    if not prior:\n+        return -37";
    private const string Reject="Raise ValueError for negative capacity.";
    private const string Missing="Return -37 for empty input.";
    private static RepositoryLesson Lesson(string diff)=>new(new string('d',40),"prior",diff,[true,false],[true,true]);

    private static RepositoryStrategy? Bind(string diff,string issue,string args,string body)=>
        RepositoryStrategy.Bind(Lesson(diff),issue,new("api.py",12,"dispatch"),
            [("api.py",12,$"def dispatch({args}):"),("api.py",18,"    "+body),
             ("api.py",21,"def unrelated(data):"),("api.py",22,"    return data[0]")]);

    [Theory]
    [InlineData(Negative,Reject,"*buffers, capacity=8, **options","return bytearray(capacity)","if capacity < 0:","    raise ValueError()")]
    [InlineData(Negative,Reject,"offset, capacity","return range(offset, capacity)","if capacity < 0:","    raise ValueError()")]
    [InlineData(Empty,"Return -37 for zero-length packets.","packets","return packets[0]","if not packets:","    return -37")]
    [InlineData(Negative,Reject,"capacity: int","return bytearray(capacity)","if capacity < 0:","    raise ValueError()")]
    [InlineData(Negative,"Raise ValueError for negative count.","count","return list(range(count))","if count < 0:","    raise ValueError()")]
    [InlineData(Empty,Missing,"items, fallback=None","return items[0]","if not items:","    return -37")]
    [InlineData("+    if not prior:\n+        return None","Return None for empty input.","records","return records[-1]","if not records:","    return None")]
    public void ReconstructsOnlyVerifiedGuardAtFirstVisibleBodyLine(string diff,string issue,string args,string body,string test,string action)
    {
        var result=Assert.IsType<RepositoryStrategy>(Bind(diff,issue,args,body));
        Assert.Equal(18,result.Anchor);
        Assert.Equal([test,action],result.Lines);
        Assert.DoesNotContain("historical data",string.Join(" ",result.Lines));
        Assert.NotEmpty(result.Verification);
    }

    [Theory]
    [InlineData(Negative,"Raise ValueError for negative input.","offset, capacity","return range(offset, capacity)")]
    [InlineData(Empty,Missing,"*values","return values[0]")]
    [InlineData(Negative,Reject,"*capacity, limit=1","return range(limit)")]
    [InlineData(Empty,Missing,"left, right","return left[0] + right[0]")]
    [InlineData(Empty,Missing,"a","return len(a)")]
    [InlineData(Empty,Missing,"a","return store.a[0]")]
    [InlineData(Empty,Missing,"a","return a[0] if a else -37")]
    [InlineData(Empty,Missing,"a","return a and a[0]")]
    [InlineData("+    elif not old:\n+        return -37",Missing,"a","return a[0]")]
    [InlineData("+    if not old:\n+    return -37",Missing,"a","return a[0]")]
    [InlineData("+    if n < 0:\n+        raise ValueError(build_message())",Reject,"capacity","return range(capacity)")]
    [InlineData("+    if not x:\n+        return -37\n+    if not y:\n+        return None",Missing,"a","return a[0]")]
    [InlineData(Empty,Missing,"a","return 'a[0]'")]
    [InlineData(Empty,Missing,"a","return 3 # a[0]")]
    [InlineData(Empty,Missing,"a","yield a[0]")]
    [InlineData(Empty,"Return None for empty input.","a","return a[0]")]
    [InlineData(Empty,Missing,"a","if not a: return None")]
    [InlineData(Negative,Reject,"capacity, height","return bytearray(height)")]
    [InlineData(Negative,Reject,"capacity","return bytearray(other)")]
    [InlineData(Negative,"Never raise ValueError for negative capacity.","capacity","return range(capacity)")]
    [InlineData("+    if n < 0:\n+        raise CustomError()","Raise CustomError for negative capacity.","capacity","return range(capacity)")]
    public void AmbiguousUnrelatedAndUnsafeCasesAbstain(string diff,string issue,string args,string body)
        =>Assert.Null(Bind(diff,issue,args,body));

    [Fact]
    public void RequiresWitnessAndExactSite()
    {
        (string Path,int Line,string Text)[] rows=[("a.py",1,"def read(a):"),("a.py",2,"    return a[0]")];
        var site=new RepositoryUpstream.Site("a.py",1,"read");
        Assert.Null(RepositoryStrategy.Bind(Lesson(Empty) with {After=[true,false]},Missing,site,rows));
        Assert.Null(RepositoryStrategy.Bind(Lesson(Empty) with {Before=[true,true]},Missing,site,rows));
        Assert.Null(RepositoryStrategy.Bind(Lesson(Empty),Missing,site with {Name="view"},rows));
        Assert.Null(RepositoryStrategy.Bind(Lesson(Empty),Missing,site with {Path="b.py"},rows));
    }

    [Fact]
    public void MultiParameterNegativeRoleMismatchAndTypeGuardsAbstain()
    {
        var modRows=new (string Path,int Line,string Text)[]{
            ("math.py",4,"def mod_div(a: int, b: int, n: int) -> int:"),
            ("math.py",5,"    assert n > 1"),
            ("math.py",6,"    assert a > 0"),
            ("math.py",7,"    return (b * 3) % n")
        };
        Assert.Null(RepositoryStrategy.Bind(Lesson(Negative),
            "Modular division must raise ValueError for a negative divisor.",
            new("math.py",4,"mod_div"),modRows));

        // Explicit parameter name matching the role still binds cleanly.
        var namedRows=new (string Path,int Line,string Text)[]{
            ("math.py",4,"def mod_div(dividend: int, divisor: int, modulus: int) -> int:"),
            ("math.py",5,"    assert modulus > 1"),
            ("math.py",6,"    assert divisor > 0"),
            ("math.py",7,"    return (dividend * 3) % modulus")
        };
        var boundNamed=Assert.IsType<RepositoryStrategy>(RepositoryStrategy.Bind(Lesson(Negative),
            "Modular division must raise ValueError for a negative divisor.",
            new("math.py",4,"mod_div"),namedRows));
        Assert.Equal(["if divisor < 0:","    raise ValueError()"],boundNamed.Lines);

        // Multiple numeric parameters with generic noun must abstain even when one has assert.
        var genericRows=new (string Path,int Line,string Text)[]{
            ("math.py",1,"def combine(left: int, right: int) -> int:"),
            ("math.py",2,"    assert left > 0"),
            ("math.py",3,"    return right * 2")
        };
        Assert.Null(RepositoryStrategy.Bind(Lesson(Negative),
            "Raise ValueError for negative input.",
            new("math.py",1,"combine"),genericRows));

        // Leading isinstance type check prevents inserting '< 0' ahead of type validation.
        var typedRows=new (string Path,int Line,string Text)[]{
            ("prime.py",9,"def check_prime(number: int) -> bool:"),
            ("prime.py",10,"    assert isinstance(number, int) and (number >= 0)"),
            ("prime.py",11,"    return number % 2 != 0")
        };
        Assert.Null(RepositoryStrategy.Bind(Lesson(Negative),
            "Raise ValueError for negative integers.",
            new("prime.py",9,"check_prime"),typedRows));

        // Single numeric parameter with assert (no isinstance) binds cleanly.
        var singleRows=new (string Path,int Line,string Text)[]{
            ("fact.py",1,"def fact(n: int) -> int:"),
            ("fact.py",2,"    assert n > 0"),
            ("fact.py",3,"    return n * 2")
        };
        var boundSingle=Assert.IsType<RepositoryStrategy>(RepositoryStrategy.Bind(Lesson(Negative),
            "Raise ValueError for negative integer.",
            new("fact.py",1,"fact"),singleRows));
        Assert.Equal(["if n < 0:","    raise ValueError()"],boundSingle.Lines);
    }

    [Fact]
    public void MultilineSignatureEmptySearchBindsCollectionParameterAtFirstBodyLine()
    {
        const string emptySearch="+    if not arr:\n+        return -1";
        var rows=new (string Path,int Line,string Text)[]{
            ("search.py",10,"def find_index("),
            ("search.py",11,"    sequence: list[int],"),
            ("search.py",12,"    target: int,"),
            ("search.py",13,") -> int:"),
            ("search.py",14,"    for idx, item in enumerate(sequence):"),
            ("search.py",15,"        if item == target:"),
            ("search.py",16,"            return idx"),
            ("search.py",17,"    return None")
        };
        var result=Assert.IsType<RepositoryStrategy>(RepositoryStrategy.Bind(
            Lesson(emptySearch),
            "Search must return -1 for an empty sequence.",
            new("search.py",10,"find_index"),
            rows));
        Assert.Equal(14,result.Anchor);
        Assert.Equal(["if not sequence:","    return -1"],result.Lines);
    }
}

public sealed class RepositoryConventionTests
{
    private const string Issue="In read_head follow the project convention for empty input.";
    private static RepositoryLesson Witness(char id,string arg,string outcome="-37")=>
        new(new string(id,40),"Prior boundary",$"+    if not {arg}:\n+        return {outcome}",[false,true],[true,true])
        {ConventionScope="local"};
    private static RepositoryUpstream View(RepositoryLesson[] history,string issue=Issue,string? scope="local",bool strategy=true)=>
        new([new("api.py",1,"read_head")],new Dictionary<string,string>{{"api.py","def read_head(rows):\n    return rows[0]\n"}},
            issue,history,true,null,[],scope,strategy);

    [Fact]
    public void TreatmentOnlyChangesAdvice()
    {
        RepositoryLesson[] history=[Witness('a',"items"),Witness('b',"records"),Witness('c',"values","None") with {ConventionScope="foreign"}];
        var cold=View([]);
        var summary=View(history,strategy:false);
        var full=View(history);
        Assert.Equal(2,full.Evidence.Length);
        Assert.Equal(summary.Evidence,full.Evidence);
        Assert.Equal(cold.Prompt+summary.Reminder,summary.Prompt);
        Assert.Equal(summary.Prompt+full.Suggestion!.Render(),full.Prompt);
        Assert.Equal(cold.Statements.Schema.GetRawText(),full.Statements.Schema.GetRawText());
        Assert.Equal(cold.Budget,full.Budget);
        Assert.Equal("    if not rows:\n        return -37\n    return rows[0]",full.Suggestion.Expected.Text);
        Assert.DoesNotContain("Insert before",summary.Reminder);
    }

    [Fact]
    public void NoConsensusOrConflictingRequestAbstains()
    {
        var a=Witness('a',"items");
        var b=Witness('b',"values");
        RepositoryUpstream[] rejected=[
            View([a]), View([a,b with {Commit=a.Commit}]), View([a,b with {After=[false,true]}]),
            View([a,b with {Change="@@ different file @@\n"+a.Change}]),
            View([a,b with {Change=b.Change.Replace("+        return","+    return")}]),
            View([a,b with {Change="-    return 1\n"+b.Change}]),
            View([a,Witness('b',"data","None")]),View([a,b],scope:"foreign"),
            View([a,b],scope:null),View([a,b],Issue+" Return None."),
            View([a,b],Issue+" Handle negative input."),View([a,b],"Fix empty input in read_head.")];
        foreach(var view in rejected)
        {
            Assert.Empty(view.Evidence);
            Assert.Null(view.Suggestion);
            Assert.Empty(view.Reminder);
        }
    }
}
