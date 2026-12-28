using System.Runtime.CompilerServices;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Tests;

public sealed class DailyFeedbackTests : IHarnessLiveObservationSink
{
    private HarnessLiveObservation? observation;
    Task IHarnessLiveObservationSink.RecordAsync(HarnessLiveObservation item, CancellationToken cancellationToken)
    {
        observation = item;
        return Task.CompletedTask;
    }

    private sealed class Stream(AgentEvent[] events) : IAgentRuntime
    {
        public async IAsyncEnumerable<AgentEvent> RunAsync(AgentRunRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (var item in events) yield return item;
        }
    }

    private async Task<HarnessDailyFeedback> Judge(string prompt, string text, params AgentEvent[] before)
    {
        var capture = new HarnessLiveCapture(this, "test", TimeSpan.Zero) { EvaluateDailyTasks = true };
        AgentEvent[] events = [..before, new AgentEvent.TextDelta(text), new AgentEvent.RunFinished(AgentRunOutcome.Completed)];
        var actual = new List<AgentEvent>();
        await foreach (var e in capture.WrapRuntime(new Stream(events)).RunAsync(
            new("s","t",[new AgentMessage(AgentRole.Assistant,"private-prior")],prompt))) actual.Add(e);
        Assert.Equal(events, actual.ToArray());
        Assert.DoesNotContain("private", JsonSerializer.Serialize(observation));
        return Assert.IsType<HarnessDailyFeedback>(observation!.Daily);
    }

    [Theory]
    [InlineData("只回复：private", "private", "verified")]
    [InlineData("只返回 JSON 对象", "{}", "format-only")]
    [InlineData("只输出 JSON 数组", "```json\n[]\n```", "mismatch")]
    [InlineData("只输出 JSON 对象", "{\"a\":1,\"a\":1}", "mismatch")]
    [InlineData("解释代码", "成功", "unknown")]
    [InlineData("读取 abc，只返回第1行", "private", "unknown")]
    public async Task NoInferredSemanticSuccess(string input, string output, string expected)
    {
        var grade = await Judge(input, output);
        Assert.Equal(expected, grade.Verdict);
        Assert.False(grade.UsageComplete);
    }

    [Fact]
    public async Task RequiresBoundReadAndDiscardsIntermediateText()
    {
        var call = new AgentEvent.ToolCallRequested("i","read_file",JsonSerializer.SerializeToElement(new {path="abc"}));
        var done = new AgentEvent.ToolCallCompleted(new("i","read_file",ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new {content="{\"sdk\":{\"version\":\"private\"}}"}))));
        const string input = "请读取 abc，只返回 sdk.version 字段的值";
        Assert.Equal("verified",(await Judge(input,"private", new AgentEvent.TextDelta("intro"),call,done)).Verdict);
        Assert.Equal("mismatch",(await Judge(input,"other",call,done)).Verdict);
        Assert.Equal("unknown",(await Judge(input,"private",call with {InvocationId="other"},done)).Verdict);
    }

    [Fact]
    public async Task CorrectionAndNonzeroExitAreSignals()
    {
        var grade = await Judge("不对，请修正", "private",
            new AgentEvent.RetryScheduled(1,2,5,"busy","private"),
            new AgentEvent.ToolCallRequested("x","shell",JsonSerializer.SerializeToElement(new {command="private"})),
            new AgentEvent.ToolCallCompleted(new("x","shell",ToolCallOutcome.Succeeded,
                new(JsonSerializer.SerializeToElement(new {exitCode=1})))));
        Assert.Equal("correction",grade.FollowUp);
        Assert.Equal(1,grade.ToolFailures);
        Assert.Equal(1,grade.CommandFailures);
        Assert.Equal(1,grade.Retries);
        Assert.Equal("unknown",grade.Verdict);
    }

    [Fact]
    public async Task LookupMayPrecedeReadButDifferentFileCannotProveAnAnswer()
    {
        var lookup = new AgentEvent.ToolCallRequested("l","glob",JsonSerializer.SerializeToElement(new {pattern="abc"}));
        var found = new AgentEvent.ToolCallCompleted(new("l","glob",ToolCallOutcome.Succeeded));
        var call = new AgentEvent.ToolCallRequested("i","read_file",JsonSerializer.SerializeToElement(new {path="abc"}));
        AgentEvent Done(string path) => new AgentEvent.ToolCallCompleted(new("i","read_file",ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new {path,content="private"}))));
        const string prompt = "查看 abc，只回复第1行";
        Assert.Equal("verified",(await Judge(prompt,"private",lookup,found,call,Done("abc"))).Verdict);
        Assert.Equal("unknown",(await Judge(prompt,"private",call,Done("xyz"))).Verdict);
    }

    [Fact]
    public async Task CommandIdentityAndExitAreSeparateFromTaskSuccess()
    {
        var call = new AgentEvent.ToolCallRequested("x","shell",JsonSerializer.SerializeToElement(new {command="dotnet build"}));
        var done = new AgentEvent.ToolCallCompleted(new("x","shell",ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new {exitCode=1}))));
        var grade = await Judge("执行 dotnet build，只返回退出码","1",call,done);
        Assert.Equal("verified",grade.Verdict);
        Assert.Equal(1,grade.CommandFailures);
        Assert.Equal("unknown",(await Judge("执行 dotnet test，只返回退出码","1",call,done)).Verdict);
    }

    [Fact]
    public async Task WriteMustBeFollowedByExactReadback()
    {
        var write = new AgentEvent.ToolCallRequested("w","write_file",JsonSerializer.SerializeToElement(new {path="VERSION",content="private"}));
        var saved = new AgentEvent.ToolCallCompleted(new("w","write_file",ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new {path="VERSION",version="1"}))));
        var read = new AgentEvent.ToolCallRequested("r","read_file",JsonSerializer.SerializeToElement(new {path="VERSION"}));
        AgentEvent Done(string content) => new AgentEvent.ToolCallCompleted(new("r","read_file",ToolCallOutcome.Succeeded,
            new(JsonSerializer.SerializeToElement(new {path="VERSION",content}))));
        const string input = "请将“private”写入 VERSION，然后读取该文件确认。";
        Assert.Equal("verified",(await Judge(input,"ok",write,saved,read,Done("private"))).Verdict);
        Assert.Equal("mismatch",(await Judge(input,"ok",write,saved,read,Done("private\n"))).Verdict);
        Assert.Equal("unknown",(await Judge(input,"ok",write,read,saved,Done("private"))).Verdict);
    }

    [Fact]
    public async Task ParallelDailyFeedbackEvaluationsNeverDropToNull()
    {
        var tasks = Enumerable.Range(0, 48).Select(async i =>
        {
            var local = new DailyFeedbackTests();
            var lookup = new AgentEvent.ToolCallRequested("l", "glob", JsonSerializer.SerializeToElement(new { pattern = "abc" }));
            var found = new AgentEvent.ToolCallCompleted(new("l", "glob", ToolCallOutcome.Succeeded));
            var call = new AgentEvent.ToolCallRequested("i", "read_file", JsonSerializer.SerializeToElement(new { path = "abc" }));
            var done = new AgentEvent.ToolCallCompleted(new("i", "read_file", ToolCallOutcome.Succeeded,
                new(JsonSerializer.SerializeToElement(new { path = "abc", content = $"line-{i}" }))));
            var grade = await local.Judge("查看 abc，只回复第1行", $"line-{i}", lookup, found, call, done);
            Assert.Equal("verified", grade.Verdict);
        });
        await Task.WhenAll(tasks);
    }
}
