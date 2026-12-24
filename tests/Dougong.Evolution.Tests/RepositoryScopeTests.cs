namespace Dougong.Evolution.Tests;

public sealed class RepositoryScopeTests
{
    private const string Js="  return this.old;\n},\n\n/** other */\nnext: function() {\n  return this.all;\n},";
    private const string Proposed="  return this.buffer;\n},\n\n/** other */\nnext: function() {\n  return this.slice;\n},";
    private static HashSet<int> Visible(int n)=>Enumerable.Range(1,n).ToHashSet();

    [Fact]
    public void PreserveRubyLoopWhenReplacingGuardedRaise()
    {
        const string source="while i < n\n  raise Error if empty?\n  consume\nend";
        var edit=RepositoryScope.Narrow(new("a.rb",1,2,"  raise EOFError if empty?"),source,Visible(4),["raise Error"]);
        Assert.Equal(new RepositoryRange("a.rb",2,2,"  raise EOFError if empty?"),edit);
    }

    [Fact]
    public void PreserveEnclosingBranchWhenReplacingRubyRaise()
    {
        const string source="if invalid\n  raise Error\nend";
        var edit=RepositoryScope.Narrow(new("a.rb",2,3,"  raise ArgumentError"),source,Visible(3),["raise Error"]);
        Assert.Equal(new RepositoryRange("a.rb",2,2,"  raise ArgumentError"),edit);
    }

    [Fact]
    public void ShrinkWholeMethodWithEnsureAndExtraEnd()
    {
        const string source="def write\n  perform\nensure\n  cleanup!\nend\ndef next_method\nend";
        var edit=RepositoryScope.Narrow(new("a.rb",1,4,"def write\n  perform!\nensure\n  cleanup!\nend"),source,Visible(7),["def write"]);
        Assert.Equal(new RepositoryRange("a.rb",2,2,"  perform!"),edit);
    }

    [Fact]
    public void PreserveRubyEnsureAndFollowingMethod()
    {
        const string source="def write\n  perform\nensure\n  cleanup!\nend\ndef next_method\nend";
        var edit=RepositoryScope.Narrow(new("a.rb",2,4,"  perform!\nensure\n  cleanup!\nend"),source,Visible(7),["def write"]);
        Assert.Equal(new RepositoryRange("a.rb",2,2,"  perform!"),edit);
    }

    [Fact]
    public void KeepOnlyFirstMemberWithMatchingBoundary()
    {
        var edit=RepositoryScope.Narrow(new("a.js",1,6,Proposed),Js,Visible(7),["this.old"]);
        Assert.Equal(new RepositoryRange("a.js",1,1,"  return this.buffer;"),edit);
    }

    [Fact]
    public void RetainBothExplicitTargets()
    {
        var edit=RepositoryScope.Narrow(new("a.js",1,7,Proposed),Js,Visible(7),["this.old","next:"]);
        Assert.Contains("this.slice",edit.Text);
    }

    [Fact]
    public void MissingBoundaryAndUndisplayedLinesFailClosed()
    {
        Assert.Throws<InvalidDataException>(()=>RepositoryScope.Narrow(new("a.js",1,6,"return 0;"),Js,Visible(7),["this.old"]));
        Assert.Throws<InvalidDataException>(()=>RepositoryScope.Narrow(new("a.js",1,6,Proposed),Js,Visible(5),["this.old"]));
    }

    [Fact]
    public void SeparatePythonSiblingFromTarget()
    {
        const string code="def a():\n    return 1\n\ndef b():\n    return 2";
        var edit=RepositoryScope.Narrow(new("a.py",1,5,code.Replace("1","4").Replace("2","5")),code,Visible(5),["def a("]);
        Assert.Equal(new RepositoryRange("a.py",2,2,"    return 4"),edit);
    }

    [Fact]
    public void RubySiblingPreservesClosingEnd()
    {
        const string code="def a\n  old\nend\ndef b\n  keep\nend";
        var edit=RepositoryScope.Narrow(new("a.rb",1,6,code.Replace("old","fresh").Replace("keep","bad")),code,Visible(6),["def a"]);
        Assert.Equal(new RepositoryRange("a.rb",2,2,"  fresh"),edit);
    }

    [Fact]
    public void InsertionKeepsItsAnchor()
    {
        var edit=new RepositoryRange("a.py",1,1,"x\ny");
        Assert.Equal(edit,RepositoryScope.Narrow(edit,"x\nz",Visible(2),["x"]));
    }

    [Fact]
    public void ClassMustFollowVisibleParents()
    {
        const string source="class A:\n    pass\nclass B:\n    pass";
        var edit=new RepositoryRange("x.py",1,1,"class C(A, B):\n    pass\n\nclass A:");
        var result=RepositoryLocalRepair.Refine(edit,source,Visible(4),"");
        Assert.Equal(4,result.Start);
        Assert.StartsWith("    pass\n\n\nclass C",result.Text);
        Assert.Throws<InvalidDataException>(()=>RepositoryLocalRepair.Refine(edit,source,Visible(2),""));
    }

    [Fact]
    public void PreserveErrorAfterConsumingData()
    {
        const string source="  item = @store.slice(@pos, n)\n  @pos += n\n  if item.size < n\n    raise EOFError, 'short'\n  end";
        var edit=new RepositoryRange("io.rb",1,2,"  left = remaining\n  raise EOFError, 'short' if n > left\n  size = n > left ? left : n\n  item = @store.slice(@pos, size)\n  @pos += size");
        Assert.DoesNotContain("raise",RepositoryLocalRepair.Refine(edit,source,Visible(5),"consume remaining bytes").Text);
        Assert.Equal(edit,RepositoryLocalRepair.Refine(edit,source,Visible(3),"consume remaining bytes"));
        Assert.Equal(edit,RepositoryLocalRepair.Refine(edit,source,Visible(5),"stop before reading"));
    }

    [Fact]
    public void ScopeIsPinnedToManifestAndExplicitlyEnabled()
    {
        string digest=new('F',64);
        var adapter=new RepositoryCampaign(digest,(_,_)=>throw new NotSupportedException(),_=>[],true,true,true);
        Assert.False(RepositoryCampaign.UsesScope(adapter.Policy(false),digest));
        Assert.True(RepositoryCampaign.UsesScope(adapter.Policy(true),digest));
        Assert.Throws<InvalidDataException>(()=>RepositoryCampaign.UsesScope(adapter.Policy(true),new string('0',64)));
    }

    [Fact]
    public void LargeSourceProducesBoundedHunk()
    {
        var source=string.Concat(Enumerable.Repeat("context\n",9100))+"old\n";
        var patch=HarnessSourceEdits.CreatePatch(new(new string('a',40),new Dictionary<string,string>{{"a.py",source}}),
            [new("a.py",source.Replace("old","fresh"))]);
        Assert.True(patch.Length<512);
        Assert.Contains("-old\n+fresh\n",patch);
    }

    [Fact]
    public void AddedMethodAfterUnchangedSiblingIsPreserved()
    {
        const string code="def init():\n    pass\n\ndef existing():\n    pass\n\n";
        var text=code.Replace("def init():","def init():\n    setup()")+"def register():\n    store()";
        var result=RepositoryScope.Narrow(new("service.py",1,5,text),code,Visible(7),["def init"]);
        Assert.Contains("def register()",result.Text);
        Assert.Contains("def existing()",result.Text);
    }

    [Fact]
    public void RelocateCaseHelperWithoutClosingSurroundingMethod()
    {
        const string code="  def route(kind)\n    case kind\n    when X\n      read\n    when Y\n      other\n    end\n  end";
        var edit=new RepositoryRange("router.rb",3,4,"    when X\n      raw\n  end\n\n  def raw\n    read\n  end\n\n  def route(kind)");
        var changed=RepositoryLocalRepair.SplitHelper(edit,code,Visible(8));
        Assert.Equal(2,changed.Length);
        Assert.Equal(1,changed[0].Start);
        Assert.EndsWith("  def route(kind)",changed[0].Text);
        Assert.Equal(new RepositoryRange("router.rb",4,4,"      raw"),changed[1]);
        Assert.Equal(edit,Assert.Single(RepositoryLocalRepair.SplitHelper(edit,code,Visible(4))));
    }

    [Fact]
    public void PreserveOffsetWhenResettingStorageAfterRead()
    {
        const string code="  @cursor += 1\n  data.get(@buf, @cursor - 1)";
        var edit=new RepositoryRange("stream.rb",2,2,"  c = data.get(@buf, @cursor)\n  if done\n    @cursor = 0\n  end\n  c");
        var result=RepositoryLocalRepair.Refine(edit,code,Visible(2),"Preserve returned values");
        Assert.Contains("data.get(@buf, @cursor - 1)",result.Text);
        Assert.Equal(edit,RepositoryLocalRepair.Refine(edit,code,Visible(2),"Change position"));
    }

    [Fact]
    public void RubyRangeExcludesRepeatedOpenerAndCloser()
    {
        const string code="  def send\n    write(data)\n    flush(data)\n  end";
        var edit=new RepositoryRange("stream.rb",2,3,code.Replace("    flush","    audit\n    flush"));
        var result=RepositoryScope.Narrow(edit,code,Visible(4),["write(data)"]);
        Assert.DoesNotContain("def send",result.Text);
        Assert.DoesNotContain("  end",result.Text);
        Assert.Contains("audit",result.Text);
    }

    [Fact]
    public void CleanupRetainsTheFirstException()
    {
        const string code="  begin\n    flush\n  ensure\n    begin\n      @sink.close\n    rescue\n      raise unless $!.nil?\n    end\n  end";
        string modified=RepositoryEffects.Restore("def close",code);
        Assert.Contains("ensure\n    pending_error = $!\n    begin",modified);
        Assert.Contains("raise unless pending_error",modified);
        Assert.Equal(code,RepositoryEffects.Restore("pending_error = 0",code));
    }

    [Fact]
    public void StringIoByteReaderRequiresMatchingReceiver()
    {
        const string code="  @reader.read_byte";
        Assert.Equal("  @reader.getbyte",RepositoryEffects.Restore("  @reader = StringIO.new data",code));
        Assert.Equal(code,RepositoryEffects.Restore("  @other = StringIO.new data",code));
    }

    [Fact]
    public void KeepIpv6BracketsExactlyOnce()
    {
        const string code="  host = @endpoint.host\n  host = \"[#{host}]\" if host.include?(':')";
        const string source="  @endpoint = URI url";
        Assert.Equal("  host = @endpoint.host",RepositoryEffects.Restore(source,code));
        var plain=code.Replace(".host",".hostname");
        Assert.Equal(plain,RepositoryEffects.Restore(source,plain));
    }
}
