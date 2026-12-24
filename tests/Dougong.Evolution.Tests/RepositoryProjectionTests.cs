namespace Dougong.Evolution.Tests;

public sealed class RepositoryProjectionTests
{
    private const string Problem="Use symbol keys as fallback for string keys.";
    private const string Code="  visit(item.type, data[item.name], context)";
    private static readonly RepositoryLesson Python=new(new string('a',40),"presence","+++ a.py\n+    if \"key\" in obj:",[false,true],[true,true]);
    private static readonly RepositoryLesson Ruby=new(new string('b',40),"missing","+++ b.rb\n+  x = h.key?('k') ? h['k'] : missing",[true,false],[true,true]);

    private static RepositoryProjection Project(params RepositoryLesson[] history) =>
        RepositoryProjection.Infer(Problem,new Dictionary<string,string>{{"t.rb",Code}},new(){{"t.rb",[1]}},history);

    [Fact]
    public void OnlyPairedHistoryProjectsPresenceCheck()
    {
        Assert.Empty(Project(Python).Edits);
        Assert.Empty(Project(Ruby).Edits);
        var p=Project(Python,Ruby);
        Assert.Equal(2,p.Evidence.Length);
        Assert.Equal("  visit(item.type, (data.key?(item.name) ? data[item.name] : data[item.name.to_sym]), context)",Assert.Single(p.Edits).Text);
    }

    [Fact]
    public void AmbiguousOrHiddenOccurrencesDoNotProject()
    {
        var files=new Dictionary<string,string>{{"t.rb",Code+"\n"+Code}};
        foreach (HashSet<int> shown in new HashSet<int>[] {[],[1,2]})
            Assert.Empty(RepositoryProjection.Infer(Problem,files,new(){{"t.rb",shown}},[Python,Ruby]).Edits);
    }
}
