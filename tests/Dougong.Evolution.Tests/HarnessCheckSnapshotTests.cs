namespace Dougong.Evolution.Tests;

public sealed class HarnessCheckSnapshotTests
{
    [Fact]
    public void MorePassesCannotCompensateForOneRegression()
    {
        HarnessCheckResult[] inputs = [new("zero",true,"a"),new("one",false,"a"),new("two",false,"a")];
        var prior = new HarnessCheckSnapshot("a", inputs);
        inputs[0] = new("zero",false,"b");
        var next = new HarnessCheckSnapshot("b",[inputs[0],new("one",true,"b"),new("two",true,"b")]);
        Assert.Equal(["zero"],prior.RegressionsIn(next));
        Assert.Equal(["zero","two"],prior.RegressionsIn(new("c",[new("one",true,"c")])));
        Assert.Empty(prior.RegressionsIn(new("d",[new("two",true,"d"),new("one",true,"d"),new("zero",true,"d")])));
    }

    [Fact]
    public void AmbiguousChecksCannotBecomeEvidence()
    {
        Assert.Throws<InvalidDataException>(() => new HarnessCheckSnapshot("a",[]));
        Assert.Throws<InvalidDataException>(() => new HarnessCheckSnapshot("a",[new("x",true,"e"),new("x",false,"f")]));
        Assert.Throws<InvalidDataException>(() => new HarnessCheckSnapshot("a",[new("x",true,"")]));
    }
}
