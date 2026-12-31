using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

// Deterministic protocol probe for single-function fixtures. No model or reference access.
internal sealed class ConventionProbe : IChatClient
{
    private bool requireStrategy;

    // Explicit task IDs only. Exercise the host's exact expansion and independent
    // checks without falling back to a guessed edit or recording model results.
    internal static async Task VerifyStrategies(string file,string pin,string root,string[] ids)
    {
        var repair=new RepositoryRepair(File.ReadAllBytes(file),pin.ToUpperInvariant());
        using var client=new ConventionProbe {requireStrategy=true};
        foreach(var id in ids)
        {
            var run=await repair.RunAsync(id,true,Path.Combine(root,"offline-strategy"),client,
                _=>new HarnessResourceUsage(1,null,"PROBE"),firstOnly:true,coordinated:true);
            var result=run.Validation;
            Console.WriteLine($"offline {id} {result.Outcome} checks={result.Checks.Count} protection={result.Protection.Count}");
            if(result.Outcome!=SdkPatchValidationOutcome.ReviewReady)Environment.ExitCode=1;
        }
    }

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
        if(requireStrategy)
        {
            var matches=Regex.Matches(prompt,@"(?m)^To accept this suggestion submit only op=apply_strategy, target=([A-F0-9]{8}), lines=\[\]\.$");
            if(matches.Count!=1)throw new InvalidDataException("Expected one executable strategy.");
            return Submit("apply_strategy",matches[0].Groups[1].Value,Array.Empty<object>());
        }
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
        return Submit(accept?"apply_strategy":"insert",target,accept?[]:lines);
    }

    private static Task<ChatResponse> Submit(string op,string target,object[] lines)
    {
        var call=new FunctionCallContent("offline","submit_fix",new Dictionary<string,object?>
            {["edits"]=new[]{new{op,target,lines}}});
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,[call]))
            {Usage=new UsageDetails{OutputTokenCount=1}});
    }
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
    public object? GetService(Type serviceType,object? serviceKey=null)=>null;
    public void Dispose(){}
}
