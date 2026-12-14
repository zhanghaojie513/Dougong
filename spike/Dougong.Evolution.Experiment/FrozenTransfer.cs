using System.Text.Json;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string TransferCandidateDirectory="20261207-080704-corpus-proposal-r2-3d626568";
    private static void ValidateTransferSelection(string split,bool model,int repeats,string? candidate,bool expanded,bool gateV3)
    {
        if(split!="development"||!model||repeats!=2||candidate is null||!expanded||gateV3)
            throw new InvalidDataException("Transfer permits only four expanded development tasks, frozen second candidate, two paired repeats; reserved evaluation remains sealed");
    }
    internal static Task<int> RunTransferAsync(string split,CancellationToken ct)
    {
        ValidateTransferSelection(split,true,2,"fixed",true,false);
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"Dougong.slnx")))root=root.Parent;
        if(root is null)throw new IOException("Repository missing");
        return RunCorpusAsync(true,2,ct,Path.Combine(root.FullName,"artifacts","evolution",TransferCandidateDirectory,"candidate.json"),split,expanded:true,transfer:true);
    }
    internal static async Task<int> CheckTransferSelectionAsync(CancellationToken ct)
    {
        var checks=new List<bool>();
        foreach(var split in new[]{"validation","final-holdout","unknown"}){try{await RunTransferAsync(split,ct);checks.Add(false);}catch(InvalidDataException){checks.Add(true);}}
        foreach(var args in new[]{("development",true,1,(string?)"fixed",true,false),("development",true,2,(string?)null,true,false),("development",true,2,(string?)"fixed",false,false),("development",true,2,(string?)"fixed",true,true)})
        {try{ValidateTransferSelection(args.Item1,args.Item2,args.Item3,args.Item4,args.Item5,args.Item6);checks.Add(false);}catch(InvalidDataException){checks.Add(true);}}
        ValidateTransferSelection("development",true,2,"fixed",true,false);checks.Add(true);
        Console.WriteLine($"TRANSFER SELECTION: {checks.Count(x=>x)}/{checks.Count}; no provider calls");return checks.All(x=>x)?0:2;
    }
    private static async Task FreezeTransferAsync(string root,string corpus,string dir,string candidatePath,CancellationToken ct)
    {
        var candidateDir=Path.GetDirectoryName(candidatePath)!;var candidate=JsonSerializer.Deserialize<CorpusCandidate>(await File.ReadAllTextAsync(candidatePath,ct),Program.Json)!;
        var evidence=await File.ReadAllBytesAsync(Path.Combine(candidateDir,"evidence.json"),ct);
        if(ByteHash(evidence)!=candidate.EvidenceHash||candidate.SkillHash!=ValidationCandidateHash||candidate.ParentSkillHash!=Program.Hash(Skill))throw new InvalidDataException("Frozen candidate provenance changed");
        using var catalog=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(corpus,"catalog.json"),ct));
        var tasks=catalog.RootElement.GetProperty("Tasks").EnumerateArray().Where(t=>t.GetProperty("Split").GetString()=="development").Select(t=>t.GetProperty("Id").GetString()).ToArray();
        if(tasks.Length!=4)throw new InvalidDataException("Four development tasks required");
        File.Copy(candidatePath,Path.Combine(dir,"candidate-provenance.json"));await File.WriteAllBytesAsync(Path.Combine(dir,"candidate-evidence.json"),evidence,ct);
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus","catalog.json"),Path.Combine(dir,"prior-catalog.json"));
        var driverDir=Path.Combine(dir,"driver-snapshot");Directory.CreateDirectory(driverDir);
        foreach(var task in catalog.RootElement.GetProperty("Tasks").EnumerateArray().Where(t=>t.GetProperty("Split").GetString()=="development"))File.Copy(Path.Combine(corpus,task.GetProperty("Driver").GetString()!),Path.Combine(driverDir,task.GetProperty("Id").GetString()+".cs.txt"));
        await File.WriteAllTextAsync(Path.Combine(dir,"current-policy.txt"),TerminalWorkflowPolicy,ct);
        var binaries=Path.Combine(dir,"runner-snapshot");Directory.CreateDirectory(binaries);foreach(var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f=>f.EndsWith(".dll",StringComparison.Ordinal)||f.EndsWith(".json",StringComparison.Ordinal)))File.Copy(f,Path.Combine(binaries,Path.GetFileName(f)));
        var snapshot=Path.Combine(dir,"experiment-source");Directory.CreateDirectory(snapshot);var hashes=new Dictionary<string,string>();foreach(var f in Directory.GetFiles(Path.Combine(root,"spike","Dougong.Evolution.Experiment")).Where(f=>f.EndsWith(".cs",StringComparison.Ordinal)||f.EndsWith(".csproj",StringComparison.Ordinal))){File.Copy(f,Path.Combine(snapshot,Path.GetFileName(f)));hashes.Add(Path.GetFileName(f),ByteHash(await File.ReadAllBytesAsync(f,ct)));}await SaveAsync(snapshot,"sha256.json",hashes,ct);
        await SaveAsync(dir,"transfer-plan.json",new{Schema="frozen-transfer-plan.v1",Split="development",Tasks=tasks,Repeats=2,ExpectedTrials=16,ExpectedPairs=8,CandidateHash=ValidationCandidateHash,ParentSkillHash=Program.Hash(Skill),EvidenceHash=candidate.EvidenceHash,CatalogHash=ExpandedCatalogHash,Order="AB/BA per task",NewCandidate=false,Retries=false,Activation=false,ReservedModelEvaluation=false,
            Rule="All sixteen scored; candidate whole-task passes greater, at least one eligible pair improves and none regress. Positive result qualifies only for further independent evaluation, never activation. Any unscored attempt is retained, no imputation/retry. No task or case reassignment, prompt/tool/budget edits, or candidate rewriting. Report prior original validation tie separately; this is transfer on consumed expanded development data, not an untouched independent test. Stop after the fixed sixteen attempts regardless of outcomes.",
            NonSkillChanges="Runner adds guarded selection/provenance/snapshots only. Both arms use original current tools/reminder and expanded fixture revision 2; no opt-in compilation guard, isolated feedback, diagnostic context, or final-request gate. Overall command deadline 65min only fits sixteen attempts; per attempt remains 180s/12 requests/8192 output/two independent builds/two verifications."},ct);
    }
}
