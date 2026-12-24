namespace Dougong.Evolution.Tests;

public sealed class RepositoryBindingTests
{
    private static string Fix(string file,string source,string proposed,string problem)
    {
        var records=RepositoryBinding.Reconcile(new Dictionary<string,string>{{file,source}},
            new(){{file,Enumerable.Range(1,source.Split('\n').Length).ToHashSet()}},[new(file,1,1,proposed)],problem);
        return Assert.Single(records).Text;
    }

    [Fact]
    public void TextReadRequiresDeclaredEncodingAndSameLength()
    {
        const string old="    title = self.stream.readAll(count)";
        const string proposal="    title = self.readStringBody(count)";
        Assert.Equal(old+".decode('utf-8')",Fix("a.py",old,proposal,"decode UTF-8"));
        Assert.Equal(proposal,Fix("a.py",old,proposal,"binary bytes"));
        Assert.Equal(proposal,Fix("a.py",old.Replace("count","n"),proposal,"UTF-8"));
        Assert.Equal(proposal,Fix("a.py",old+"\n    def readStringBody(count):",proposal,"UTF-8"));
    }

    [Fact]
    public void BindOnlyNewSingletonHelperInAnUnambiguousModule()
    {
        const string old="module Outer\n  module Inner\n  end\nend";
        const string added="    def self.copy_item(x)\n      x.dup\n    end\n    self.class.copy_item(x)";
        Assert.Contains("Inner.copy_item(x)",Fix("a.rb",old,added,""));
        Assert.Equal(added,Fix("a.rb",old+"\n  module Other\n  end",added,""));
    }

    [Fact]
    public void ImmutableInitializationMustNotSilentlyDiscardValue()
    {
        const string old="    self.code = code";
        const string added="def __init__(self,code):\n    try:\n        self.code = code\n    except AttributeError:\n        pass";
        Assert.Contains("object.__setattr__(self, 'code', code)",Fix("a.py",old,added,"immutable exception"));
        Assert.Equal(added,Fix("a.py",old,added,"ordinary class"));
    }

    [Fact]
    public void DuplicateRubyTerminatorRequiresVisibleMatchingBlock()
    {
        const string source="    if short\n      raise EOFError\n    end";
        const string replacement="    if short\n      raise ReadError\n    end";
        string Review(string proposal,params int[] visible) => Assert.Single(RepositoryBinding.Reconcile(
            new Dictionary<string,string>{{"io.rb",source}},new(){{"io.rb",visible.ToHashSet()}},
            [new("io.rb",1,2,proposal)],"")).Text;
        Assert.Equal("    if short\n      raise ReadError",Review(replacement,1,2,3));
        Assert.Equal(replacement,Review(replacement,1,2));
        var different=replacement.Replace("short","empty");
        Assert.Equal(different,Review(different,1,2,3));
    }
}
