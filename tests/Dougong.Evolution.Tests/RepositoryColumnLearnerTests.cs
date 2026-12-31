namespace Dougong.Evolution.Tests;

public class RepositoryColumnLearnerTests
{
    [Fact]
    public void UnseenLengthsAndDisagreementAbstain()
    {
        RepositoryAlignment first = new(["a","b"],["a","z"],["a","b"]);
        var model = new RepositoryColumnLearner([first]);
        Assert.Null(model.Predict(["x"],["y"]));
        Assert.Null(model.Predict(["c","d"],["e","d"]));
        Assert.Null(model.Predict(["c","d"],["c","d"]));
        Assert.Equal(new[]{"c","d"}, model.Predict(["c","d"],["c","q"]));
        var refined = new RepositoryColumnLearner([first,new(["h","i"],["q","i"],["h","i"])]);
        Assert.Equal(new[]{"c","d"}, refined.Predict(["c","d"],["e","d"]));
        Assert.Equal(new[]{"a","b"}, refined.Predict(first.Reference,first.Before));
    }

    [Fact]
    public void RejectMalformedAndQuarantineContradictionsByLength()
    {
        Assert.Throws<ArgumentException>(() => new RepositoryColumnLearner([new(["a"],[],["a"])]));
        var model = new RepositoryColumnLearner([new(["a"],["x"],["a"]),new(["a"],["x"],["z"]),
            new(["a","b"],["x","y"],["b","a"])]);
        Assert.Null(model.Predict(["a"],["x"]));
        Assert.Equal(new[]{"d","c"},model.Predict(["c","d"],["x","y"]));
    }
}
