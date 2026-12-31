namespace Dougong.Evolution.Tests;

public class RepositoryDispatchLearningTests
{
    [Fact]
    public void LearnsFromSingleDispatchesAndRejectsLeakage()
    {
        string Pick(params RepositoryDispatchObservation[] rows) =>
            RepositoryDispatchLearning.Choose("new", ["a", "b"], rows);
        RepositoryDispatchObservation a = new("one", "a", 10, true);
        RepositoryDispatchObservation b = new("two", "b", 100, false);
        Assert.Equal("a", Pick());
        Assert.Equal("b", Pick(a));
        Assert.Equal("a", Pick(a,b));
        Assert.Equal("b", Pick(a with { Tokens = 1000 },b with { Retained = true }));
        Assert.Equal("a", Pick(a with { Tokens = null }));
        Assert.Throws<InvalidDataException>(() => Pick(a, a));
        Assert.Throws<InvalidDataException>(() => Pick(a with { Family = "NEW" }));
        Assert.Throws<InvalidDataException>(() => Pick(a with { Tokens = 0 }));
    }

    [Fact]
    public void PredictsEditsWithoutChangingTheOriginalVerdict()
    {
        var model = new RepositoryTestHistory([new([2,1],false),new([2,3],true),new([2,4],true)]);
        Assert.Equal(1, model.Feature);
        Assert.True(model.PredictEdit([2,3]));
        Assert.False(model.PredictEdit([2,1]));
        Assert.Throws<InvalidDataException>(() => model.PredictEdit([1]));
        Assert.Throws<InvalidDataException>(() => model.PredictEdit([1,double.NaN]));
        Assert.Null(new RepositoryTestHistory([]).PredictEdit([1]));
        Assert.Null(new RepositoryTestHistory([new([1],true),new([1],false)]).PredictEdit([1]));
    }
}
