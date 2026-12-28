using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

// Deterministic protocol probe for single-function fixtures. No model or reference access.
internal sealed class ConventionProbe : IChatClient
{
    internal static async Task Run(string file,string pin,string root)
    {
        var bytes=File.ReadAllBytes(file);
        var batch=JsonSerializer.Deserialize<RepositoryRepairBatch>(bytes)!;
        using var client=new ConventionProbe();
        foreach(var mode in new[]{"cold","summary","strategy"})
        {
            var repair=new RepositoryRepair(bytes,pin,mode=="strategy");
            foreach(var task in batch.Tasks)
            {
                var result=await repair.RunAsync(task.Id,mode!="cold",Path.Combine(root,mode),client,
                    _=>new HarnessResourceUsage(1,null,"PROBE"),firstOnly:true,coordinated:true);
                Console.WriteLine($"{mode} {task.Id} {result.Validation.Outcome}");
            }
        }
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,
        CancellationToken cancellationToken=default)
    {
        var prompt=messages.Last().Text!;
        var arg=Regex.Match(prompt,@"(?m)^\w{8}\|def \w+\((\w+)\):$").Groups[1].Value;
        var target=Regex.Match(prompt,@"(?m)^([A-F0-9]{8})\| +return ").Groups[1].Value;
        var test=prompt.Contains("negative input")?$"if {arg} < 0:":$"if not {arg}:";
        var effect=Regex.Match(prompt,@"(?m)^Related witnessed invariant .*? input, (.+)\.$").Groups[1].Value;
        if(effect.Length==0)effect="return None";
        var proposal=Regex.Match(prompt,@"(?m)^Insert before (\w+):\n(if .+:)\n    (.+)$");
        if(proposal.Success)
        {
            target=proposal.Groups[1].Value;
            test=proposal.Groups[2].Value;
            effect=proposal.Groups[3].Value;
        }
        var lines=new[]{new{depth=0,code=test},new{depth=1,code=effect}};
        var accept=prompt.Contains("op=apply_strategy",StringComparison.Ordinal);
        var call=new FunctionCallContent("offline","submit_fix",new Dictionary<string,object?>
            {["edits"]=new[]{new{op=accept?"apply_strategy":"insert",target,lines=accept?[]:lines}}});
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,[call]))
            {Usage=new UsageDetails{OutputTokenCount=1}});
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
    public object? GetService(Type serviceType,object? serviceKey=null)=>null;
    public void Dispose(){}
}
