using System.Security.Cryptography;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Aggregate from one archived attempt. No source, prompts or private results.</summary>
public sealed record HarnessRepairObservation(string TaskId, string EvidenceId, long Tokens,
    int Rejections, JsonValueKind[] FailedPublicOutputs)
{
    public string? Rule {get;init;}
    public string[]? Signatures {get;init;}
}

public sealed partial class HarnessProjectCatalog
{
    private HarnessRepairObservation[]? history;

    /// <summary>Re-execute a completed development submission on shareable probes only.
    /// A reusable rule requires both a witnessed mismatch and a successful counterfactual.</summary>
    public HarnessRepairObservation LearnRepair(string taskId,string evidenceId,string source,long tokens,int rejections,
        CancellationToken ct=default)
    {
        var p=projects[Hash(taskId)];
        if (!structuralReview || p.Files.Count!=1 || source.Length is 0 or >16384)
            throw new InvalidDataException("Invalid learning source.");
        HarnessBehavior[] rows=[..p.Examples,..checks[taskId]];
        var files=new Dictionary<string,string>{{p.Files.Single().Key,source}};
        var errors=new List<HarnessBehavior>();
        var keys=new HashSet<string>();
        foreach(var row in rows)
            if(!CheckProbe(files,row,ct,out var detail))
            {
                errors.Add(row);
                keys.Add(Preflight.Cause(row,detail)+":"+Hash(Preflight.Shape(row)));
            }
        var replacement=keys.Contains("numeric:"+Hash(JsonValueKind.Number.ToString())) ?
            Preflight.Fit(rows,ct) : null;
        return new(taskId,evidenceId,tokens,rejections,errors.Select(t=>t.Expected.ValueKind).ToArray())
            { Rule=replacement?.Strategy,Signatures=keys.Order(StringComparer.Ordinal).ToArray() };
    }

    /// <summary>Extract only candidate development failures and measured usage. The caller
    /// must load the finished journal and corresponding boundary records from a trusted store.</summary>
    public byte[] ExportRepairExperience(JsonElement journal, Func<string,JsonElement> readBoundary)
    {
        if(journal.GetProperty("stage").GetString()!="finished" ||
            journal.GetProperty("parentRun").ValueKind!=JsonValueKind.Null)
            throw new InvalidDataException("Expected a finished development run.");
        var development=journal.GetProperty("plan").GetProperty("developmentTasks").EnumerateArray()
            .Select(t=>t.GetProperty("id").GetString()).ToHashSet();
        var baseline=journal.GetProperty("result").GetProperty("original");
        var index=projects.Values.ToDictionary(p=>Hash(Hash(p.Id)));
        var rows=new Dictionary<string,HarnessRepairObservation>();
        foreach(var trial in journal.GetProperty("trials").EnumerateArray())
        {
            var key=trial.GetProperty("taskId").GetString()!;
            if(!development.Contains(key) || JsonElement.DeepEquals(baseline,trial.GetProperty("version"))) continue;
            var result=trial.GetProperty("result");
            var id=result.GetProperty("evidenceId").GetString()!;
            if(!Guid.TryParseExact(id,"N",out _) || !index.TryGetValue(key,out var p))
                throw new InvalidDataException("Unbound development record.");
            var boundary=readBoundary(id);
            var generated=boundary.GetProperty("generated");
            var probes=checks[p.Id];
            if(!JsonElement.DeepEquals(generated,JsonSerializer.SerializeToElement(probes,HarnessBundleRules.Json)))
                throw new InvalidDataException("Development probes changed.");
            var failures=boundary.GetProperty("correctedAttempts").EnumerateArray()
                .Select(n=>n.GetInt32()).Distinct().Order().ToArray();
            if(failures.Any(i=>i<0 || i>=probes.Count)) throw new InvalidDataException("Unknown probe.");
            if (boundary.TryGetProperty("submissions",out var log) && log.GetArrayLength()>0 &&
                log[0].TryGetProperty("source",out var first) && first.ValueKind==JsonValueKind.String)
            {
                rows[key]=LearnRepair(p.Id,id,first.GetString()!,
                    result.GetProperty("metrics").GetProperty("usage").GetProperty("tokens").GetInt64(),
                    result.GetProperty("executionEvidence").GetProperty("rejectedEdits").GetInt32());
                continue;
            }
            rows[key]=new(p.Id,id,result.GetProperty("metrics").GetProperty("usage").GetProperty("tokens").GetInt64(),
                result.GetProperty("executionEvidence").GetProperty("rejectedEdits").GetInt32(),
                failures.Select(i=>probes[i].Expected.ValueKind).ToArray());
        }
        if(rows.Count!=development.Count) throw new InvalidDataException("Incomplete development history.");
        return JsonSerializer.SerializeToUtf8Bytes(rows.Values);
    }

    /// <summary>Bind a trusted, separately frozen set of observations before attaching tool histories.</summary>
    public HarnessProjectCatalog WithRepairExperience(ReadOnlySpan<byte> bytes,string pin)
    {
        if (!structuralReview || projects.Values.Any(p=>p.Files.Count!=1) || history!=null || Protocol!=null || bytes.Length is 0 or >1048576 ||
            Convert.ToHexString(SHA256.HashData(bytes))!=pin) throw new InvalidDataException("Invalid repair history.");
        var rows=JsonSerializer.Deserialize<HarnessRepairObservation[]>(bytes,new JsonSerializerOptions {
            AllowDuplicateProperties=false,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
        if (rows is not {Length:>=2 and <=512} || rows.Any(r=>r==null ||
            string.IsNullOrWhiteSpace(r.TaskId) || projects.ContainsKey(Hash(r.TaskId)) ||
            !Guid.TryParseExact(r.EvidenceId,"N",out _) || r.Tokens is <1 or >3000000 ||
            r.Rejections is <0 or >2 || r.FailedPublicOutputs is not {Length:<=16} ||
            r.Rule is not (null or "proportional-round") || r.Signatures is {Length:>16} ||
            r.Signatures?.Any(k=>k==null || k.Length>128)==true ||
            r.FailedPublicOutputs.Any(k=>!Enum.IsDefined(k)||k==JsonValueKind.Undefined)) ||
            rows.Select(r=>r.EvidenceId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Length ||
            rows.Select(r=>r.TaskId).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Overlapping or malformed experience.");
        return new HarnessProjectCatalog(this){ history=rows, Digest=Hash(Digest+"repair-v2/"+pin), inferred=inferred };
    }

    internal sealed class Repair(HarnessRepairObservation[] records,HarnessBehavior[] visible)
    {
        internal HarnessRepairPreview Draft(CancellationToken ct)=>Preflight.Draft(visible,records,ct);
        internal string[] Match(Submission attempt)=>records.Where(r=>r.Signatures!=null &&
            attempt.Failures.Any(f=>r.Signatures.Contains(f.Cause+":"+Hash(Preflight.Shape(visible[f.Index])))))
            .Select(r=>r.EvidenceId).ToArray();
        private readonly HarnessRepairObservation[] failures=records.Where(r=>r.Signatures==null && r.Rejections>0 &&
            visible.Any(t=>r.FailedPublicOutputs.Contains(t.Expected.ValueKind))).ToArray();
        private readonly long target=Math.Clamp(records.Select(r=>r.Tokens).Order().ElementAt(records.Length/2),4000,12000);
        internal int Matches => failures.Length;
        internal string[] Advice => failures.SelectMany(r=>r.FailedPublicOutputs).Distinct()
            .Where(k=>visible.Any(t=>t.Expected.ValueKind==k)).Select(k=>k switch {
                JsonValueKind.Array=>"Check ordering, duplicates, empty lists and nesting.",
                JsonValueKind.Object=>"Check exact keys, omitted fields versus null and nested structures.",
                JsonValueKind.String=>"Preserve whitespace, casing and specified error strings.",
                JsonValueKind.Number=>"Check boundaries, zero and integer rounding.",
                JsonValueKind.True=>"Earlier implementations rejected valid inputs. Test valid boundaries and optional forms before tightening rejection rules.",
                JsonValueKind.False=>"Earlier implementations accepted invalid inputs. Check the complete input, not just a matching substring.",
                _=>"Check invalid inputs and exact JSON types."
            }).Distinct().Take(2).ToArray();
        internal int Limit(long spent, int rejections)
        {
            long remaining=Math.Max(0,target-spent);
            // A short billing history includes prompt tokens. Keep room for reasoning
            // and a complete tool call even after an expensive first submission.
            return 3072+(int)(remaining/(rejections==0 ? 4 : 8));
        }
        internal string? Previous;
        internal string? Edit;
        internal bool Used => Edit!=null;
        internal static string? Apply(string source,string patch)=>Apply(source,patch,out _);
        internal static string? Apply(string source,string patch,out string cause)
        {
            cause="malformed-edit";
            if (patch.Length>16384 || !patch.StartsWith("@@",StringComparison.Ordinal)) return null;
            try
            {
                var parts=JsonSerializer.Deserialize<string[]>(patch[2..]);
                if (parts is not [{Length:>0} before,{} after]) return null;
                if(before==after){cause="unchanged-edit";return null;}
                int index=source.IndexOf(before,StringComparison.Ordinal);
                if(index<0){cause="missing-anchor";return null;}
                if(index!=source.LastIndexOf(before,StringComparison.Ordinal)){cause="ambiguous-anchor";return null;}
                cause="applied";
                return source[..index]+after+source[(index+before.Length)..];
            }
            catch(JsonException){return null;}
        }
    }
}
