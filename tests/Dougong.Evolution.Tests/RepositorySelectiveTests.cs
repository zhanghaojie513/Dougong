namespace Dougong.Evolution.Tests;

public class RepositorySelectiveTests
{
    private static readonly string Origin = new('a',40);
    private static readonly RepositoryPolicy Policy = new("Check the contract.",[Origin],new string('a',64),null);
    private const string Problem = "blank receipt quantity defaults";
    private static RepositoryCalibration[] Evidence() =>
        (from i in Enumerable.Range(1,6)
         from r in Enumerable.Range(0,2)
         select new RepositoryCalibration(Policy.Digest(),Problem,new RepositoryTransferPair(
             $"family{i}",r,false,true,10,12))).ToArray();

    [Fact]
    public void LocalChangeIsBoundToUniqueContext()
    {
        const string src="def rate(amount):\n    return amount * 2\n";
        var rule=RepositoryRewrite.Learn(new(Origin,src,src.Replace("* 2","* 3")))!;
        Assert.Equal("prefix "+src.Replace("* 2","* 3"),rule.Apply("prefix "+src));
        Assert.Null(rule.Apply(src+src));
        Assert.Null(rule.Apply("unrelated function"));
        Assert.Null(RepositoryRewrite.Learn(new(Origin,src,src)));
    }

    [Fact]
    public void AdviceRequiresMeasuredTransferAndLocalSupport()
    {
        var rows=Evidence();
        bool Allowed()=>RepositoryApplicability.Allows(Policy,Problem,"fresh",["origin"],rows,3);
        Assert.True(Allowed());
        Assert.False(RepositoryApplicability.Allows(Policy,"unrelated display","fresh",["origin"],rows,3));
        Assert.False(RepositoryApplicability.Allows(Policy,Problem,"FAMILY3",["origin"],rows,3));
        Assert.False(RepositoryApplicability.Allows(Policy,Problem,"origin",["origin"],rows,3));
        Assert.False(RepositoryApplicability.Allows(Policy with {Advice="changed"},Problem,"fresh",["origin"],rows,3));
        rows[0]=rows[0] with {Pair=rows[0].Pair with {CandidateCost=null}};
        Assert.False(Allowed());
        rows[0]=rows[0] with {Pair=rows[0].Pair with {CandidateCost=10,BaselinePassed=true,CandidatePassed=false}};
        Assert.False(Allowed());
    }

    [Fact]
    public void DuplicateCommandsOrMissingControlCannotQualify()
    {
        var exe=Path.GetFullPath("check");
        var first=new SdkRepositoryCheck("test",exe,["first"],1);
        var plan=new SdkPatchValidationPlan(".",Origin,[],[first,first with{Name="second"},new("c",exe,["ctrl"])]);
        Assert.False(RepositoryRepair.Independent(plan));
        var second=new SdkRepositoryCheck("second",exe,["other"],1);
        Assert.False(RepositoryRepair.Independent(plan with {Checks=[first,second,new("c",exe,["ctrl"],1)]}));
        Assert.True(RepositoryRepair.Independent(plan with {Checks=[first,second,new("c",exe,["ctrl"])]}));
    }
}
