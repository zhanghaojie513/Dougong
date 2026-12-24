using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Tests;

public sealed class StructuralReviewTests
{
    private static HarnessBehavior Row(string[] input, object output) =>
        new("run.js",JsonSerializer.SerializeToElement(input),JsonSerializer.SerializeToElement(output));

    private static HarnessProjectCatalog Build(HarnessBehavior[] rows, bool structural = true, string spec = "Transform records")
    {
        var task = new HarnessProject("fixture",spec,
            new(){["run.js"]="function run(rows){return null}"},rows[..2],[]);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new[]{
            new HarnessIndependentEvidence(task.Id,"fixture/1",task.Requirement,rows)});
        return HarnessProjectCatalog.WithIndependentScoring([task],bytes,
            Convert.ToHexString(SHA256.HashData(bytes)),structuralReview:structural);
    }

    [Fact]
    public void IncompleteCellIsCheckedOnlyForExplicitSizeContracts()
    {
        const string spec="Each cell is three columns wide and four rows high (3x4). If not a valid size return INVALID.";
        var rows=Enumerable.Range(0,12).Select(i=>Row([i.ToString("D3"),"   ","   ","   "],"ok")).ToArray();
        Assert.Equal(6,Build(rows).DerivedCount("fixture"));
        var catalog=Build(rows,true,spec);
        Assert.Equal(7,catalog.DerivedCount("fixture"));
        var bad=new Dictionary<string,string>{{"run.js","function run(x){return 'ok'}"}};
        Assert.False(catalog.ReplayCases("fixture",bad).Derived.Last());
        bad["run.js"]="function run(x){return x[0].length%3?'INVALID':'ok'}";
        Assert.True(catalog.ReplayCases("fixture",bad).Derived.Last());
        rows[^1]=Row(["000 ","    ","    ","    "],"INVALID");
        Assert.Equal(6,Build(rows,true,spec).DerivedCount("fixture"));
    }

    [Fact]
    public async Task UniqueSkewAndAssignmentRecoverGridWithoutAnotherCall()
    {
        var catalog=Build([
            Row(["."],""),Row(["A"],"A"),Row(["B"],"B"),
            Row(["A ."],""),Row(["B"," B"],"B"),
            Row([". A"," A ."],"A"),Row(["B ."," . B"],""),
            Row(["A ."," . A"],""),
            Row([". . B"," . B .","  B . ."],"B"),
            Row(["A . ."," . A .","  . . A"],""),
            Row([". A A"," A . ."],"A"),
            Row(["A B"," B A"],"B")]);
        using var client=new NoCalls();
        var fix=await catalog.RepairAsync("fixture",client);
        Assert.NotNull(fix.Replacement);
        Assert.Equal(0,fix.Tokens);
        Assert.Equal((2,4,6),catalog.Review("fixture",new Dictionary<string,string>{{"run.js",fix.Replacement}}));
    }

    [Fact]
    public async Task AmbiguousDirectionDoesNotAuthorizeDraft()
    {
        var rows=Enumerable.Range(1,12).Select(n=>Row([new string('.',n*2-1).Replace("..",". ")],"")).ToArray();
        rows[0]=Row(["A"],"A");
        rows[1]=Row(["B B"],"B");
        using var client=new NoCalls();
        await Assert.ThrowsAsync<NotSupportedException>(()=>Build(rows).RepairAsync("fixture",client));
    }

    [Fact]
    public void ScaleNeedsConfirmedLinearityAndDoesNotDuplicateScoringInputs()
    {
        static HarnessBehavior Report(int n) => Row(Enumerable.Repeat("sale",n).ToArray(),
            new[]{"Key |  N |  P", $"a   |{n,3} |{n*3,3}", $"b   |{n,3} |  0"});
        var rows=Enumerable.Range(1,13).Where(n=>n!=7).Select(Report).ToArray();
        var catalog=Build(rows);
        Assert.Equal(7,catalog.DerivedCount("fixture"));
        Assert.NotEqual(catalog.Digest,Build(rows,false).Digest);
        var bad=new Dictionary<string,string>{{"run.js","""
            function run(x){const n=x.length;return ['Key |  N |  P','a   |  '+n+' |  '+(3*n),'b   |  '+n+' |  0']}
            """}};
        Assert.False(catalog.ReplayCases("fixture",bad).Derived.Last());
        rows[^1]=Report(7);
        Assert.Equal(6,Build(rows).DerivedCount("fixture"));
        rows[^1]=Report(13);
        rows[1]=rows[1] with {Expected=rows[0].Expected};
        Assert.Equal(6,Build(rows).DerivedCount("fixture"));
    }

    private sealed class NoCalls : IChatClient
    {
        public void Dispose() {}
        public object? GetService(Type serviceType,object? serviceKey=null)=>null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
            CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
    }
}
