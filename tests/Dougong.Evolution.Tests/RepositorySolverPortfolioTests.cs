namespace Dougong.Evolution.Tests;

public class RepositorySolverPortfolioTests
{
    private static string Choose(params RepositorySolverTrial[] rows) =>
        RepositorySolverPortfolio.Explore("new", ["loop"], ["whole","edit"], rows);

    [Fact]
    public void LearnsFromMatchedTrialsAndPrefersCheaperTies()
    {
        Assert.Equal("whole", Choose());
        Assert.Equal("edit", Choose(new("a",["if"],"whole",true,5),new("a",["if"],"edit",true,2)));
        Assert.Equal("whole", Choose(new("a",["if"],"whole",false,5),new("a",["if"],"edit",true,2),
            new("b",["loop"],"whole",true,5),new("b",["loop"],"edit",false,2)));
    }

    [Fact]
    public void RejectsOverlapAndMissingCostsOrPeers()
    {
        Assert.Throws<InvalidDataException>(() => Choose(new RepositorySolverTrial("a",["if"],"whole",true,5)));
        Assert.Throws<InvalidDataException>(() => Choose(new("NEW",["if"],"whole",true,5),new("NEW",["if"],"edit",true,2)));
        Assert.Throws<InvalidDataException>(() => Choose(new("a",["if"],"whole",true,0),new("a",["if"],"edit",true,2)));
    }

    [Fact]
    public void DefaultRequiresStableSupportAndNoRegression()
    {
        string Pick(params RepositorySolverTrial[] rows) =>
            RepositorySolverPortfolio.Choose("new", ["x"], ["whole","edit"], rows);
        RepositorySolverTrial[] a = [new("a",["x"],"whole",true,9),new("a",["x"],"edit",true,1)];
        RepositorySolverTrial[] b = [new("b",["x"],"whole",true,9),new("b",["x"],"edit",true,1)];
        Assert.Equal("whole", Pick(a));
        Assert.Equal("edit", Pick([..a,..b]));
        Assert.Equal("whole", Pick([..a,..b,new("c",["x"],"whole",true,9),new("c",["x"],"edit",false,1)]));
        Assert.Equal("whole", Pick([..a,..b,new("c",["x"],"whole",true,1),new("c",["x"],"edit",true,10)]));
    }
}
