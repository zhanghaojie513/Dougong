using Acornima;
using Acornima.Ast;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Host-approved development repair. Only use redistributable source and public probes.</summary>
public sealed record HarnessModuleRepair(string TaskId, string EvidenceId, string Before, string After,
    HarnessBehavior[] PublicCases);

public sealed partial class HarnessProjectCatalog
{
    private HarnessModuleRepair[]? modules;
    private string[] adapters=[];
    private static readonly Regex Field = new(@"^[A-Za-z][A-Za-z0-9]{0,39}\z", RegexOptions.CultureInvariant);

    /// <summary>Extract portable functions from a trusted finished journal. The host supplies
    /// accepted files by evidence ID and must approve any source before reuse in another task.</summary>
    public byte[] ExportModuleRepairs(JsonElement journal, Func<string,Dictionary<string,string>> loadFiles,
        CancellationToken ct=default)
    {
        if(journal.GetProperty("stage").GetString()!="finished" ||
            journal.GetProperty("parentRun").ValueKind!=JsonValueKind.Null)
            throw new InvalidDataException("Expected a finished primary run.");
        var dev=journal.GetProperty("plan").GetProperty("developmentTasks").EnumerateArray()
            .Select(t=>t.GetProperty("id").GetString()).ToHashSet();
        var index=projects.Values.ToDictionary(p=>Hash(Hash(p.Id)));
        var seen=new HashSet<Guid>();
        var results=new List<HarnessModuleRepair>();
        var learned=new HashSet<(string,string)>();
        foreach(var t in journal.GetProperty("trials").EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            var key=t.GetProperty("taskId").GetString()!;
            if(!dev.Contains(key)) continue;
            var score=t.GetProperty("result");
            if(!score.GetProperty("completed").GetBoolean() ||
                score.GetProperty("executionEvidence").GetProperty("behaviorPassed").ValueKind!=JsonValueKind.Number)
                continue;
            var id=score.GetProperty("evidenceId").GetString()!;
            if(!Guid.TryParseExact(id,"N",out var guid) || guid==Guid.Empty || !seen.Add(guid) ||
                !index.TryGetValue(key,out var p))
                throw new InvalidDataException("Unbound module record.");
            var files=loadFiles(id);
            var visible=p.Examples.Concat(checks[p.Id]).ToArray();
            if(files.Count!=p.Files.Count || p.Files.Keys.Any(k=>!files.TryGetValue(k,out var code) ||
                code is not {Length: >0 and <=16384})) throw new InvalidDataException("Incomplete source.");
            if(!visible.All(test=>Pass(files,test,ct))) continue;
            foreach(var (file,original) in p.Files)
            {
                var fixedCode=files[file];
                var direct=visible.Where(test=>test.Via==null && test.Module==file)
                    .Select(test=>test with {Relation=null}).ToArray();
                if(direct.Length is 0 or >16 || fixedCode.Length>8192 || Parse(fixedCode)==null ||
                    !fixedCode.StartsWith("function "+file[..^3]+"(",StringComparison.Ordinal) ||
                    !Field.IsMatch(file[..^3]) || direct.All(test=>Pass(new(){{file,original}},test,ct)) ||
                    !direct.All(test=>Pass(new(){{file,fixedCode}},test,ct)) || !learned.Add((p.Id,file))) continue;
                results.Add(new(p.Id,id,original,fixedCode,direct));
            }
        }
        var bytes=JsonSerializer.SerializeToUtf8Bytes(results);
        if(results.Count is 0 or >64 || bytes.Length>1048576) throw new InvalidDataException("Invalid export size.");
        return bytes;
    }

    /// <summary>Offline control only. Score the unchanged snapshot without authorizing a submission.</summary>
    public bool[] AuditOriginalModules(string id,CancellationToken ct=default)
    {
        var p=projects[Hash(id)];
        return p.Tests.Select(t=>Pass(p.Files,t,ct)).ToArray();
    }

    /// <summary>Bind a trusted development archive before attaching protocol histories. A digest
    /// binds bytes only. The host must approve provenance and disclosure of the repaired functions.</summary>
    public HarnessProjectCatalog WithModuleRepairs(ReadOnlySpan<byte> archive, string approvedSha256,
        CancellationToken ct = default)
    {
        if (modules != null || Protocol != null || projects.Values.Any(p=>p.Files.Count!=2) ||
            archive.Length is 0 or >1048576 || Convert.ToHexString(SHA256.HashData(archive))!=approvedSha256)
            throw new InvalidDataException("Invalid module archive.");
        var repairs=JsonSerializer.Deserialize<HarnessModuleRepair[]>(archive,new JsonSerializerOptions {
            AllowDuplicateProperties=false, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow });
        if (repairs is not { Length: >=1 and <=64 }) throw new InvalidDataException("Empty or excessive history.");
        var seen=new HashSet<(Guid,string)>();
        var owners=new Dictionary<Guid,string>();
        var learned=new HashSet<string>();
        foreach(var r in repairs)
        {
            if (r==null || string.IsNullOrWhiteSpace(r.TaskId) || projects.ContainsKey(Hash(r.TaskId)) ||
                !Guid.TryParseExact(r.EvidenceId,"N",out var guid) || guid==Guid.Empty ||
                r.Before is not {Length: >0 and <=8192} || r.After is not {Length: >0 and <=8192} ||
                r.PublicCases is not {Length: >=1 and <=16} || r.PublicCases[0]?.Module is not {} file ||
                !file.EndsWith(".js",StringComparison.Ordinal) || !Field.IsMatch(file[..^3]) ||
                Parse(r.After) is not {} function || !seen.Add((guid,file)) ||
                owners.TryGetValue(guid,out var owner) && owner!=r.TaskId || !r.After.StartsWith("function "+file[..^3]+"(",StringComparison.Ordinal) ||
                r.PublicCases.Any(t=>t==null || t.Module!=file || t.Via!=null || t.Relation!=null ||
                    t.Input.ValueKind==JsonValueKind.Undefined || t.Expected.ValueKind==JsonValueKind.Undefined) ||
                r.PublicCases.All(t=>Pass(new(){{file,r.Before}},t,ct)) ||
                !r.PublicCases.All(t=>Pass(new(){{file,r.After}},t,ct)))
                throw new InvalidDataException("Expected a witnessed public repair.");
            owners[guid]=r.TaskId;
            var calls=function.DescendantNodes().OfType<CallExpression>()
                .Select(call=>r.After[call.Callee.Range.Start..call.Callee.Range.End]).ToHashSet();
            foreach(var op in new[]{"Array.from","Number","String","Math.abs"})
                if(calls.Contains(op) &&
                    Rewrite(r.Before,op).Any(code=>r.PublicCases.All(t=>Pass(new(){{file,code}},t,ct))))
                    learned.Add(op);
        }
        return new HarnessProjectCatalog(this){ modules=repairs, adapters=learned.Order().ToArray(), Digest=Hash(Digest+"modules-v2/"+approvedSha256), inferred=inferred };
    }

    /// <summary>Only direct public failures are eligible. Abstain on ambiguity or broken composition.</summary>
    public Dictionary<string,string>? PreviewModules(string id,CancellationToken ct=default)
    {
        var p=projects[Hash(id)];
        return Compose(p,[..p.Examples,..checks[id]],modules,ct,conversions:adapters);
    }

    private static FunctionDeclaration? Parse(string code)
    {
        try
        {
            var script=new Parser().ParseScript(code);
            return script.Body.Count==1 && script.Body[0] is FunctionDeclaration f &&
                f.Params.Count==1 && f.Params[0] is Identifier ? f : null;
        }
        catch(SyntaxErrorException) { return null; }
    }

    // Infer a unary input conversion only if applying it alone also repairs the old program.
    private static IEnumerable<string> Rewrite(string code,string op)
    {
        if(Parse(code) is not {} function) yield break;
        var arg=((Identifier)function.Params[0]).Name;
        yield return code.Insert(function.Body.Range.Start+1,$"{arg}={op}({arg});");
        foreach(var call in function.DescendantNodes().OfType<CallExpression>().Take(16))
        {
            if(call.Callee is Identifier {Name:"String"} && call.Arguments.Count==1 &&
                call.Arguments[0] is Identifier id && id.Name==arg)
                yield return code.Insert(call.Range.End,")").Insert(call.Range.Start,op+"(");
        }
    }

    /// <summary>Replay a rejected submission against public probes. Never replace a passing module.</summary>
    public Dictionary<string,string>? PreviewSubmissionRepair(string id,IReadOnlyDictionary<string,string> submitted,
        CancellationToken ct=default)
    {
        var p=projects[Hash(id)];
        if(submitted.Count!=p.Files.Count || p.Files.Keys.Any(k=>!submitted.TryGetValue(k,out var code) ||
            code is not {Length: >0 and <=16384})) throw new InvalidDataException("Incomplete submission.");
        return Compose(p,[..p.Examples,..checks[id]],modules,ct,submitted,adapters);
    }

    private static string[] Fields(IEnumerable<HarnessBehavior> samples) => samples
        .Where(t=>t.Input.ValueKind==JsonValueKind.Array)
        .SelectMany(t=>t.Input.EnumerateArray()).Where(x=>x.ValueKind==JsonValueKind.Object)
        .SelectMany(x=>x.EnumerateObject()).Select(x=>x.Name).Distinct().Order(StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> Adapt(HarnessModuleRepair r,string file,string[] target)
    {
        var source=Fields(r.PublicCases);
        if(source.Length!=target.Length || source.Length>2 || target.Any(k=>!Field.IsMatch(k))) yield break;
        var function=Parse(r.After)!;
        var fields=function.DescendantNodes().OfType<MemberExpression>().Where(m=>!m.Computed)
            .Select(m=>m.Property).OfType<Identifier>().OrderByDescending(id=>id.Range.Start).ToArray();
        foreach(var keys in target.Length==2 ? new[]{target,target.Reverse().ToArray()} : new[]{target})
        {
            var code=r.After;
            foreach(var field in fields)
            {
                var i=Array.IndexOf(source,field.Name);
                if(i>=0) code=code[..field.Range.Start]+keys[i]+code[field.Range.End..];
            }
            yield return "function "+file[..^3]+code[function.Id!.Range.End..];
        }
    }

    private static Dictionary<string,string>? Compose(HarnessProject p,HarnessBehavior[] visible,
        HarnessModuleRepair[]? records,CancellationToken ct,
        IReadOnlyDictionary<string,string>? submitted=null,string[]? conversions=null)
    {
        if(records==null || !visible.Any(t=>t.Via!=null)) return null;
        var current=p.Files.Keys.ToDictionary(k=>k,k=>(submitted??p.Files)[k]);
        var changed=false;
        var result=new Dictionary<string,string>();
        foreach(var (file,original) in p.Files)
        {
            var direct=visible.Where(t=>t.Module==file && t.Via==null).ToArray();
            if(direct.Length==0) return null;
            if(direct.All(t=>Pass(current,t,ct)))
            {
                if(submitted==null || current[file].Trim()==original.Trim()) return null;
                result.Add(file,current[file]);
                continue;
            }
            if(direct.Length<3) return null;
            changed=true;
            var keys=Fields(direct);
            var replacements=records.Where(r=>direct.Any(t=>t.Input.ValueKind==r.PublicCases[0].Input.ValueKind &&
                    t.Expected.ValueKind==r.PublicCases[0].Expected.ValueKind))
                .SelectMany(r=>Adapt(r,file,keys));
            var candidates=(direct.All(t=>t.Input.ValueKind==JsonValueKind.String) ? conversions??[] : []).SelectMany(op=>Rewrite(current[file],op)).Concat(replacements).Distinct()
                .Where(code=>code.Length<=16384 && code.Trim()!=original.Trim() &&
                    direct.All(t=>Pass(new(){{file,code}},t,ct))).Take(2).ToArray();
            if(candidates.Length!=1) return null;
            result.Add(file,candidates[0]);
        }
        return changed && visible.All(t=>Pass(result,t,ct)) ? result : null;
    }
}
