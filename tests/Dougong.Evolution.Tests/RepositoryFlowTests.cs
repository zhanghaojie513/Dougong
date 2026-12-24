namespace Dougong.Evolution.Tests;

public class RepositoryFlowTests
{
    private static RepositoryRange[] Compile(string extension,string source,string anchor,string operation,bool counts=false) =>
        RepositoryFlow.Compile("transport."+extension,source,Enumerable.Range(1,source.Split('\n').Length).ToHashSet(),[anchor],operation,counts);

    [Fact]
    public void SkippingLengthPrefixedRecordsUsesTheDecoderCursor()
    {
        const string source="class Reader\n  def initialize(reader)\n    @reader = reader\n  end\n  def skip_record\n    skip(length)\n  end\nend";
        Assert.True(RepositoryFlow.MethodScope(["def skip_record"]));
        Assert.Equal("rewind_read",RepositoryFlow.MethodOperation(["def skip_record","def read_record"]));
        var edit=Assert.Single(Compile("rb",source,"def skip_record","rewind_read"));
        Assert.Equal(6,edit.Start);
        Assert.Equal(6,edit.End);
        Assert.Contains("_dgIO_src = @reader",edit.Text);
        Assert.Contains("skip(length)",edit.Text);
    }

    [Fact]
    public void RequireOneTransactionDirectionForAllBindings()
    {
        Assert.Equal("stage_record",RepositoryFlow.MethodOperation(["def writeA(","def write_a("]));
        Assert.Equal("rewind_read",RepositoryFlow.MethodOperation(["def readFoo(","def read_foo"]));
        Assert.Throws<InvalidDataException>(()=>RepositoryFlow.MethodOperation(["def writeA(","def read_a"]));
        Assert.Throws<InvalidDataException>(()=>RepositoryFlow.MethodOperation(["encode"]));
    }

    [Fact]
    public void SelectedErrorPolicyControlsRewindFailure()
    {
        const string code="def read_record\n  read_part\nend";
        var edit=Assert.Single(RepositoryFlow.Compile("a.rb",code,new HashSet<int>{1,2,3},["def read_record"],"rewind_read",false,false));
        Assert.Contains("rescue StandardError\n      raise",edit.Text);
        Assert.DoesNotContain("rescue StandardError\n      nil",edit.Text);
    }

    [Fact]
    public void OneShotPublicationDoesNotInterpretLegacyReturnValues()
    {
        const string code="def write_field(value)\n  @trans.write(value)\nend";
        var edit=Assert.Single(Compile("rb",code,"def write_field","stage_record"));
        Assert.EndsWith("_dgIO_target.write(_dgIO_tmp.string)",edit.Text);
        Assert.DoesNotContain("write_returns_count",edit.Text);
    }

    [Fact]
    public void DoNotOfferSingleStatementOperationsForCodecMethods()
    {
        Assert.True(RepositoryFlow.MethodScope(["def writeThing(", "  def write_thing("]));
        Assert.False(RepositoryFlow.MethodScope(["def writeThing(","sink.write("]));
        Assert.False(RepositoryFlow.MethodScope(["def initialize("]));
    }

    [Fact]
    public void StageOnlyVisibleMethodAndRestoreSinkBeforePublishing()
    {
        const string source="    def write_record(self, n):\n        self.put(n)\n        self.put(n)\n\n    def next(self):\n        pass";
        var edit=Assert.Single(Compile("py",source,"def write_record","stage_record",true));
        Assert.Equal((2,3),(edit.Start,edit.End));
        Assert.Contains("finally:\n            self.trans = _dgIO_target",edit.Text);
        Assert.True(edit.Text.IndexOf("finally:",StringComparison.Ordinal)<edit.Text.IndexOf("_dgIO_target.write(",StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(()=>RepositoryFlow.Compile("a.py",source,new HashSet<int>{1,2,3},["def write_record"],"stage_record",true));
    }

    [Fact]
    public void RefuseEarlyReturnInStagedWriter()
    {
        const string code="def write_record\n  return if done\n  put(data)\nend";
        Assert.Throws<InvalidDataException>(()=>Compile("rb",code,"def write_record","stage_record"));
    }

    [Fact]
    public void RewindFailurePreservesPrimaryException()
    {
        const string code="def read_record\n  read_part\nend\ndef other\nend";
        var edit=Assert.Single(Compile("rb",code,"def read_record","rewind_read"));
        Assert.Equal((2,2),(edit.Start,edit.End));
        Assert.Contains("_dgIO_src.seek(_dgIO_pos)",edit.Text);
        Assert.EndsWith("    raise\n  end",edit.Text);
    }

    [Fact]
    public void ReadGuardPreservesOriginalBranch()
    {
        const string code="    if self.reader.read(SIZE) == self.marker:\n        return True";
        var edit=Assert.Single(Compile("py",code,"if self.reader.read","read_exact"));
        Assert.EndsWith("    if _dgIO_value == self.marker:",edit.Text);
        Assert.Equal(1,edit.End);
    }

    [Fact]
    public void FlowBundleRequiresFirstSubmissionAndPinnedDigest()
    {
        var digest=new string('A',64);
        var campaign=new RepositoryCampaign(digest,(_,_)=>throw new NotSupportedException(),_=>[],true,true,true,false,true);
        Assert.False(RepositoryCampaign.UsesFlow(campaign.Policy(false),digest));
        var bundle=campaign.Policy(true);
        Assert.True(RepositoryCampaign.UsesFlow(bundle,digest));
        Assert.Equal((true,false),RepositoryCampaign.ReadSubmission(bundle,digest));
        Assert.Throws<InvalidDataException>(()=>RepositoryCampaign.UsesFlow(bundle,new string('B',64)));
        Assert.Throws<ArgumentException>(()=>new RepositoryCampaign(digest,(_,_)=>throw new NotSupportedException(),_=>[],true,true,true,true,true));
    }

    [Fact]
    public void CountedWriteEvaluatesThePayloadOnceAndPreservesLegacySink()
    {
        var text=Assert.Single(Compile("py","    self.out.write(pack(data))","self.out.write","write_all",true)).Text;
        Assert.Equal(2,text.Split("pack(data)").Length);
        Assert.Contains("write_returns_count",text);
        Assert.Contains("_dgIO_builtins.type(_dgIO_size) is not _dgIO_builtins.int",text);
        Assert.Contains("_dgIO_pos += _dgIO_size",text);
    }

    [Fact]
    public void RubyWriteKeepsEmptyGuardAndUsesByteOffsets()
    {
        var text=Assert.Single(Compile("rb","  @sink.write(data) unless data.empty?","@sink.write","write_all")).Text;
        Assert.StartsWith("  unless data.empty?",text);
        Assert.Contains(".byteslice(",text);
        Assert.Contains(".between?(1, _dgIO_left)",text);
    }

    [Fact]
    public void ExactReadStopsAtEof()
    {
        var py=Assert.Single(Compile("py","b = reader.read(n)","reader.read","read_exact")).Text;
        Assert.Contains("if not _dgIO_part:",py);
        Assert.Contains("b = bytes(_dgIO_buf)",py);
        var rb=Assert.Single(Compile("rb","@reader.read(n)","@reader.read","read_exact")).Text;
        Assert.Contains("raise EOFError",rb);
    }

    [Fact]
    public void DetachBeforeCallbacksOnlyWhenBothResetLinesAreVisible()
    {
        const string code="if (this.notify) {\n  this.notify(msg);\n}\nthis.queue = [];\nthis.count = 0;";
        var edits=Compile("js",code,"if (this.notify)","detach_queue");
        Assert.StartsWith("this.queue = [];\nthis.count = 0;\nif",edits[0].Text);
        Assert.Equal(new RepositoryRange("transport.js",4,5,""),edits[1]);
        Assert.Throws<InvalidDataException>(()=>RepositoryFlow.Compile("a.js",code,new HashSet<int>{1,2,3,4},["if (this.notify)"],"detach_queue",false));
    }

    [Fact]
    public void RejectClearingLivePayloadOrCollidingLocal()
    {
        Assert.Throws<InvalidDataException>(()=>Compile("rb","@sink.write(@buf)\n@buf = Bytes.empty","@sink.write","detach_queue"));
        Assert.Throws<InvalidDataException>(()=>Compile("py","_dgIO_pos = 1\nsink.write(x)","sink.write","write_all"));
    }

    [Fact]
    public void PreserveOriginalHandleDuringReentrantClose()
    {
        var text=Assert.Single(Compile("py","self.stream.close()\nself.stream = None","self.stream.close","detach_handle")).Text;
        Assert.Equal("_dgIO_saved = self.stream\nself.stream = None\n_dgIO_saved.close()",text);
    }

    [Fact]
    public void RejectNonAdjacentFinalizerAndCopyOnlyAtWrite()
    {
        Assert.Throws<InvalidDataException>(()=>Compile("py","self.flush()\nother()\nself.stream.close()","self.flush","close_both"));
        var edit=Assert.Single(Compile("js","this.queue.push(chunk);\nnext();","queue.push","own_bytes"));
        Assert.Equal(new RepositoryRange("transport.js",1,1,"this.queue.push(Buffer.from(chunk));"),edit);
    }
}
