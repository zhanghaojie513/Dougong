namespace Dougong.Evolution.Tests;

public class RepositoryBoundaryTests
{
    private const string Py="    def submit(self, rows: list, total: int):\n        return total";
    private const string Js="const submit = (rows, total) => {\n    return total;\n};";
    private static string Compile(string path,string code,string[] shapes,string format) =>
        Assert.Single(RepositoryBoundary.Compile(path,code,new HashSet<int>{1},["submit"],shapes,format)).Text;

    [Fact]
    public void SameIntentUsesNativeChecksAndCopiesBothLevels()
    {
        var py=Compile("input.py",Py,["pairs","scalar"],"u16");
        var js=Compile("input.js",Js,["pairs","scalar"],"u16");
        Assert.StartsWith(Py.Split('\n')[0]+"\n",py);
        Assert.StartsWith(Js.Split('\n')[0]+"\n",js);
        Assert.Contains("type(v) is int and 0 <= v <= 65535",py);
        Assert.Contains("Number.isSafeInteger(v) && v >= 0 && v <= 65535",js);
        Assert.Contains("len(r) != 2",py);
        Assert.Contains("r.length !== 2",js);
        Assert.Contains("rows = [[_dgWire(x) for x in r] for r in rows]",py);
        Assert.Contains("rows = rows.map(r => r.map(_dgWire))",js);
        Assert.Contains("total = _dgWire(total)",py);
        Assert.Contains("total = _dgWire(total)",js);
    }

    [Fact]
    public void RefusesUnknownLanguagesShapesAndMisalignedSignatures()
    {
        Assert.Throws<InvalidDataException>(()=>Compile("input.rb",Py,["matrix","scalar"],"i32"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.py",Py,["matrix"],"i32"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.py",Py,["matrix","unknown"],"i32"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.js",Js,["skip","skip"],"i32"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.js",Js,["vector","scalar"],"expression"));
    }

    [Fact]
    public void HiddenOrAmbiguousEntrypointsAreRejected()
    {
        Assert.Throws<InvalidDataException>(()=>RepositoryBoundary.Compile("a.py",Py,new HashSet<int>{2},["def submit"],["matrix","scalar"],"i32"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.py",Py+"\n        _dgWire = 0",["vector","scalar"],"safe"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.py",Py.Replace("return total","'''doc'''"),["vector","scalar"],"text"));
        Assert.Throws<InvalidDataException>(()=>Compile("input.js",Js.Replace("rows","...rows"),["vector","scalar"],"bool"));
    }

    [Fact]
    public void PolicyKeepsFirstAttemptAndDoesNotUpgradeEarlierBundles()
    {
        var digest=new string('A',64);
        var campaign=new RepositoryCampaign(digest,(_,_)=>throw new NotImplementedException(),_=>[],true,true,true,true);
        Assert.Equal((true,false),RepositoryCampaign.ReadSubmission(campaign.Policy(false),digest));
        Assert.Equal((true,true),RepositoryCampaign.ReadSubmission(campaign.Policy(true),digest));
        var old=new RepositoryCampaign(digest,(_,_)=>throw new NotImplementedException(),_=>[],true,true,true);
        Assert.Equal((false,false),RepositoryCampaign.ReadSubmission(old.Policy(true),digest));
        Assert.Throws<InvalidDataException>(()=>RepositoryCampaign.ReadSubmission(campaign.Policy(true),new string('B',64)));
    }
    [Fact]
    public void ExplicitRangeCannotBeWidenedByModelChoice()
    {
        Assert.Equal("u32",RepositoryBoundary.DeclaredFormat("Unsigned 32-bit range, uint32"));
        Assert.Equal("i16",RepositoryBoundary.DeclaredFormat("signed 16 bits"));
        Assert.Null(RepositoryBoundary.DeclaredFormat("32 items"));
        Assert.Throws<InvalidDataException>(()=>RepositoryBoundary.DeclaredFormat("signed 16-bit and unsigned 32-bit"));
        Assert.Throws<InvalidDataException>(()=>RepositoryBoundary.DeclaredFormat("int64"));
    }
    [Fact]
    public void LocalNamesAndBlankLinesAreNotEntryDeclarations()
    {
        var source="var score = function (items) {\n    let score = 0;\n    return score;\n};";
        var edit=Assert.Single(RepositoryBoundary.Compile("a.js",source,new HashSet<int>{1,2,3},["score = "],["vector"],"i16"));
        Assert.Equal(1,edit.Start);
        Assert.Equal(1,edit.End);
        Assert.Contains("_dgWire",Compile("a.py",Py.Replace("\n","\n\n"),["vector","scalar"],"text"));
    }
}
