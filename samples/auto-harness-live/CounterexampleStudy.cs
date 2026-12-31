using System.Text.Json;
using Dougong.Evolution;

// The SDK owns revision and terminal validation. The external host owns model dispatch and sandboxing.
internal static class CounterexampleStudy
{
    private sealed record Cases(RepositoryProbe[] Feedback,RepositoryProbe[] Holdout,int Budget);
    private sealed record Execution(string? Source,string[]? Results);
    private static T Read<T>()=>JsonSerializer.Deserialize<T>(Console.ReadLine()??throw new EndOfStreamException())
        ??throw new InvalidDataException();

    internal static async Task Run()
    {
        var batch=Read<Cases>();
        var outputs=new Dictionary<string,string>();
        var result=await RepositoryCounterexamples.SearchAsync(batch.Feedback,batch.Holdout,batch.Budget,
            (revision,_)=>{
                Console.WriteLine(JsonSerializer.Serialize(new {revision}));
                return Task.FromResult(Read<string>());
            },
            (program,_)=>{
                Console.WriteLine(JsonSerializer.Serialize(new {apply=program}));
                var execution=Read<Execution>();
                outputs.Clear();
                if(execution.Source!=null)
                {
                    var cases=batch.Feedback.Concat(batch.Holdout).ToArray();
                    if(execution.Results?.Length!=cases.Length)throw new InvalidDataException();
                    for(int i=0;i<cases.Length;i++)outputs.Add(cases[i].Input,execution.Results[i]);
                }
                return Task.FromResult(execution.Source);
            },
            (_,input,_)=>Task.FromResult(outputs.GetValueOrDefault(input)));
        Console.WriteLine(JsonSerializer.Serialize(new {result.Attempts,passed=result.VerifiedPatch!=null}));
    }
}
