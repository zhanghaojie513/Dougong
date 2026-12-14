using System.Text.Json;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private const string GateV3CatalogHash = "307F653AD17008160A0ED616AF5D0B3BE33FB399C8319EF962F2BA2DC5E43121";
    private const string GateV3CalibrationHash = "A7B5A9082DEBC773AE29D288DD1F6CF73793A477B24AD1A2A3E9FC5621048306";
    private static void ValidateGateV3Selection(string split, bool model, int repeats, string? candidate, bool expanded)
    {
        if (split != "development" || candidate is not null || expanded || model && repeats != 2)
            throw new InvalidDataException("Gate fixture v3 permits only the original Skill, two development baseline attempts; no reserved evaluation, candidates or retries");
    }
    private static void ValidateGateV3Catalog(JsonElement catalog, string hash)
    {
        var tasks=catalog.GetProperty("Tasks").EnumerateArray().ToArray();
        if(hash!=GateV3CatalogHash || catalog.GetProperty("Schema").GetString()!="historical-gates-development.v3"
            || tasks.Length!=1 || tasks[0].GetProperty("Id").GetString()!="workspace-gates" || tasks[0].GetProperty("Split").GetString()!="development")
            throw new InvalidDataException("Gate fixture v3 catalog changed after freeze");
    }
    private static async Task FreezeGateV3Async(string root,string corpus,string dir,CancellationToken ct)
    {
        var calibration=Path.Combine(root,"artifacts","evolution","20261209-gate-v3-calibration-r2");
        var bytes=await File.ReadAllBytesAsync(Path.Combine(calibration,"report.json"),ct);
        using var report=JsonDocument.Parse(bytes);
        if(ByteHash(bytes)!=GateV3CalibrationHash || !report.RootElement.GetProperty("Passed").GetBoolean() || !report.RootElement.GetProperty("Complete").GetBoolean())
            throw new InvalidDataException("Gate v3 calibration not complete or mutated");
        using var calibrationPlan=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(calibration,"manifest.json"),ct));
        if(calibrationPlan.RootElement.GetProperty("CatalogHash").GetString()!=GateV3CatalogHash)
            throw new InvalidDataException("Calibration catalog mismatch");
        File.Copy(Path.Combine(calibration,"report.json"),Path.Combine(dir,"calibration-report.json"));
        File.Copy(Path.Combine(calibration,"manifest.json"),Path.Combine(dir,"calibration-manifest.json"));
        File.Copy(Path.Combine(corpus,"drivers","workspace-gates.cs.txt"),Path.Combine(dir,"driver.cs.txt"));
        await File.WriteAllTextAsync(Path.Combine(dir,"current-policy.txt"),TerminalWorkflowPolicy,ct);
        await File.WriteAllTextAsync(Path.Combine(dir,"baseline.SKILL.md"),Skill,ct);
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus-next","catalog.json"),Path.Combine(dir,"parent-catalog.json"));
        File.Copy(Path.Combine(root,"spike","Dougong.Evolution.Experiment","corpus","catalog.json"),Path.Combine(dir,"prior-catalog.json"));
        var snapshot=Path.Combine(dir,"runner-snapshot");Directory.CreateDirectory(snapshot);
        foreach(var file in Directory.GetFiles(AppContext.BaseDirectory))
            if(file.EndsWith(".dll",StringComparison.Ordinal)||file.EndsWith(".json",StringComparison.Ordinal))File.Copy(file,Path.Combine(snapshot,Path.GetFileName(file)));
        var sources=Path.Combine(dir,"experiment-source");Directory.CreateDirectory(sources);
        var hashes=new Dictionary<string,string>();
        var sourceRoot=Path.Combine(root,"spike","Dougong.Evolution.Experiment");
        foreach(var file in Directory.GetFiles(sourceRoot).Where(p=>p.EndsWith(".cs",StringComparison.Ordinal)||p.EndsWith(".csproj",StringComparison.Ordinal)))
        {
            File.Copy(file,Path.Combine(sources,Path.GetFileName(file)));
            hashes.Add(Path.GetFileName(file),ByteHash(await File.ReadAllBytesAsync(file,ct)));
        }
        await SaveAsync(sources,"sha256.json",hashes,ct);
        await SaveAsync(dir,"baseline-plan.json",new{
            Schema="gate-v3-baseline-plan.v1",CatalogSha256=GateV3CatalogHash,CalibrationSha256=GateV3CalibrationHash,SkillHash=Program.Hash(Skill),
            Tasks=new[]{"workspace-gates"},Split="development",Repeats=2,ExpectedTrials=2,Seconds=180,Rounds=12,ModelCalls=12,Builds=2,PublicVerifications=2,
            CompilationPolicy="syntax-only.v1",WorkflowPolicyHash=Program.Hash(TerminalWorkflowPolicy),
            Plan="Original Skill/current tools/current reminder on revised development fixture only. Two fresh attempts, fixed order repeat 1 then 2; no retries, new candidates, precommit compilation, reserved evaluation, activation or pooling with old scores. Unsubmitted attempts remain unscored. Calibration completed before model calls."
        },ct);
    }
}
