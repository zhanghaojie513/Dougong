using System.Text.Json;

namespace Dougong.Evolution.Tests;

public sealed class RepositoryEditProgramTests
{
    private const string Program="""{"forms":["original","drop"],"rank":["+both","-lines","+order"]}""";

    [Fact]
    public void VerifiedFormAndLexicographicPriorityDetermineChoice()
    {
        var p=new RepositoryEditProgram(Program);
        RepositoryEditOption[] options=[
            new("original",1,0,2,1,10,0),new("original",1,1,2,7,40,1),
            new("drop",1,1,1,4,12,2),new("merge",1,1,3,2,120,3)];
        Assert.Equal(2,p.Choose(options));
        Assert.Equal(1,new RepositoryEditProgram(Program.Replace(",\"drop\"","")).Choose(options));
        Assert.Equal(3,new RepositoryEditProgram(Program.Replace("drop","merge")).Choose(options));
        Assert.Equal(1,p.Choose([options[0] with {Control=1},options[1] with {Lines=1}]));
        Assert.Throws<InvalidDataException>(()=>p.Choose([options[1]]));
        Assert.Throws<InvalidDataException>(()=>p.Choose([options[0] with {Control=2}]));
    }

    [Theory]
    [InlineData("both","hidden")]
    [InlineData("drop","shell")]
    [InlineData("-lines","+both")]
    [InlineData("+both","both")]
    [InlineData("original","drop")]
    public void RejectsUnknownAndDuplicateFields(string from,string to)
        =>Assert.Throws<InvalidDataException>(()=>new RepositoryEditProgram(Program.Replace(from,to)));

    [Fact]
    public void RejectsAdditionalData()
    {
        Assert.Throws<JsonException>(()=>new RepositoryEditProgram(Program.Replace("{","{\"command\":0,")));
        Assert.Throws<JsonException>(()=>new RepositoryEditProgram(Program.Replace("{","{\"forms\":[],")));
    }

    [Fact]
    public void RemovalMeasuresHarmAndImprovementSeparately()
    {
        Assert.Equal([1,-1,0],RepositoryEditProgram.RemovalEffect([false,true,false],[true,false,false]));
        Assert.Throws<InvalidDataException>(()=>RepositoryEditProgram.RemovalEffect([false,true],[true]));
        Assert.Throws<InvalidDataException>(()=>RepositoryEditProgram.RemovalEffect([],[]));
    }
}
