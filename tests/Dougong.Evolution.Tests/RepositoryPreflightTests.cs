namespace Dougong.Evolution.Tests;

public sealed class RepositoryPreflightTests
{
    private static RepositoryRange[] Run(string source,RepositoryRange edit,string change="",int? hidden=null)
    {
        var shown=Enumerable.Range(1,source.Split('\n').Length).Where(i=>i!=hidden).ToHashSet();
        return RepositoryPreflight.Prepare(new Dictionary<string,string>{{edit.Path,source}},
            new(){{edit.Path,shown}},[edit],change==""?[]:[new(new string('a',40),"decode",change,[false,true],[true,true])]);
    }

    [Fact]
    public void DuplicateBlockRequiresVisibleAndSubstantiveContext()
    {
        var edit=new RepositoryRange("a.rb",1,1,"call\nrescue SomeError\nend");
        const string source="old\nrescue SomeError\nend";
        Assert.Equal("call",Assert.Single(Run(source,edit)).Text);
        Assert.Equal(edit,Assert.Single(Run(source,edit,hidden:2)));
        var braces=edit with {Text="call\nend\nend"};
        Assert.Equal(braces,Assert.Single(Run("old\nend\nend",braces)));
    }

    [Fact]
    public void WholeMethodRequiresMatchedHistoryAndTwoWrappers()
    {
        const string source="def f(s, v)\n  case s.kind\n  when :a\n    return Integer(v)\n  when :b\n    return b\n  when :c\n    return c\n  end\nend";
        const string history="+ other.adapter.decode(x)";
        var first=source.Replace("return b","return s.adapter.decode(b)");
        var both=first.Replace("return c","return s.adapter.decode(c)");
        var edit=new RepositoryRange("a.rb",1,10,both);
        Assert.Equal(2,Run(source,edit).Length);
        Assert.Equal(2,Run(source,edit,"+ other.adapter.encode(x)").Length);
        Assert.Single(Run(source,edit with {Text=first},history));
        Assert.Contains(Run(source,edit,history),e=>e.Start==4 && e.Text=="    return s.adapter.decode(Integer(v))");
    }
}
