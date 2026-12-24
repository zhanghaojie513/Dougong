using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class RepositorySubmissionTests
{
    [Fact]
    public void ArrayEditsPreserveBlankLinesAndRejectNestedBreaks()
    {
        var obj=JsonSerializer.SerializeToElement(new{edits=new[]{new{text=new[]{"a","","b"}},new{text=new[]{"c\nd"}}}});
        var edits=RepositorySubmission.Normalize(obj).GetProperty("edits");
        Assert.Equal("a\n\nb",edits[0].GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Array,edits[1].GetProperty("text").ValueKind);
    }

    [Fact]
    public void TruncatedMethodNeverDeletesHiddenBody()
    {
        var edit=new RepositoryRange("a.rb",1,4,"def f(x, options = {})\n  call(x, options)");
        const string code="def f(x)\n  call(x)\n  save(x)\nend";
        Assert.Equal(2,RepositorySubmission.Align(edit,code,new HashSet<int>{1,2}).End);
        Assert.Equal(4,RepositorySubmission.Align(edit,code,new HashSet<int>{1}).End);
    }

    [Fact]
    public void RequireUniqueModuleBinding()
    {
        var edit=new RepositoryRange("t.py",2,2,"    raise errors.Bad()");
        var shown=new HashSet<int>{2};
        Assert.Equal("    raise pkg.errors.Bad()",RepositorySubmission.Align(edit,"import pkg.errors\n    pass",shown).Text);
        Assert.Equal(edit,RepositorySubmission.Align(edit,"import pkg.errors\n    pass\nimport errors",shown));
    }

    [Fact]
    public void NewClassCannotCaptureExistingInitializer()
    {
        var edit=new RepositoryRange("t.py",1,2,"class F(Exception):\n    pass\n\n\nclass BadException(BaseException):\n    \"\"\"Bad input\"\"\"");
        var aligned=RepositorySubmission.Align(edit,"class F(Exception):\n    pass\n    def __init__(self):",new HashSet<int>{1,2,3});
        Assert.StartsWith("class BadException",aligned.Text);
        Assert.EndsWith("class F(Exception):\n    pass",aligned.Text);
    }

    [Fact]
    public void PreflightPairKeepsBothHistoryPoliciesEnabled()
    {
        var pin=new string('B',64);
        var pair=new RepositoryCampaign(pin,(_,_)=>throw new NotSupportedException(),_=>throw new NotSupportedException(),true);
        Assert.Equal((true,false),RepositoryCampaign.ReadPolicy(pair.Policy(false),pin));
        Assert.Equal((true,true),RepositoryCampaign.ReadPolicy(pair.Policy(true),pin));
        var original=new RepositoryCampaign(pin,(_,_)=>throw new NotSupportedException(),_=>throw new NotSupportedException());
        Assert.Equal((true,false),RepositoryCampaign.ReadPolicy(original.Policy(true),pin));
    }

    [Fact]
    public async Task ActivePolicyBoundToItsManifest()
    {
        var pin=new string('A',64);
        var adapter=new RepositoryCampaign(pin,(_,_)=>throw new NotSupportedException(),_=>throw new NotSupportedException());
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var store=new HarnessBundleStore(dir.FullName);
            var active=await store.ActivateAsync(await store.ImportAsync(adapter.Policy(true)),0,"test");
            var bundle=await store.ReadAsync(active.Version);
            Assert.True(RepositoryCampaign.UsesHistory(bundle,pin));
            Assert.Throws<InvalidDataException>(()=>RepositoryCampaign.UsesHistory(bundle,new string('B',64)));
        }
        finally {dir.Delete(true);}
    }
}
