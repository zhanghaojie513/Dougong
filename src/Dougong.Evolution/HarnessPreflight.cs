using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Isolated proposal, never an authorization to submit or promote.</summary>
public sealed record HarnessRepairPreview(string? Source,string? Strategy,string[] EvidenceIds);

public sealed record HarnessLocalDiagnosis(string? Patch,string[] Causes,int[] FailedChecks,int Alternatives);

public sealed partial class HarnessProjectCatalog
{
    internal sealed record ProbeFailure(int Index,string Cause,string Detail);
    internal sealed record LocalTrial(string Strategy,int Offset,string Before,string After,int[] Failed);
    internal sealed class Submission
    {
        public required JsonElement Arguments {get;init;}
        public string? Source {get;set;}
        public string? Reason {get;set;}
        public string? Cause {get;set;}
        public List<ProbeFailure> Failures {get;}=[];
        public List<LocalTrial> Edits {get;}=[];
        public string? Proposal {get;set;}
        public string[] Lessons {get;set;}=[];
        public int[] Regressions {get;set;}=[];
        public bool Accepted {get;set;}
    }

    /// <summary>Reproduce the draft with or without the frozen history. Only shared rows are available here.</summary>
    public HarnessRepairPreview PreviewRepair(string id,bool useExperience=true,CancellationToken ct=default)
    {
        var p=projects[Hash(id)];
        if (!structuralReview || p.Files.Count!=1) throw new InvalidOperationException("Structural review required.");
        return Preflight.Draft([..p.Examples,..checks[id]], useExperience ? history ?? [] : [],ct);
    }

    /// <summary>Run a bounded local search without staging anything or inspecting private cases.</summary>
    public HarnessLocalDiagnosis DiagnoseLocal(string id,string source,CancellationToken ct=default)
    {
        var p=projects[Hash(id)];
        if(!structuralReview || p.Files.Count!=1 || source.Length is 0 or >16384)
            throw new InvalidDataException("Expected an isolated single-module proposal.");
        HarnessBehavior[] rows=[..p.Examples,..checks[id]];
        var files=new Dictionary<string,string>{{p.Files.Single().Key,source}};
        var attempt=new Submission{Arguments=JsonSerializer.SerializeToElement(source),Source=source};
        for(int i=0;i<rows.Length;i++)
            if(!CheckProbe(files,rows[i],ct,out var actual))
                attempt.Failures.Add(new(i,Preflight.Cause(rows[i],actual),actual));
        var patch=Preflight.Locate(attempt,rows,ct);
        return new(patch,attempt.Failures.Select(f=>f.Cause).Distinct().ToArray(),
            attempt.Failures.Select(f=>f.Index).ToArray(),attempt.Edits.Count);
    }

    internal static class Preflight
    {
        internal static string Cause(HarnessBehavior t,string detail)
        {
            if (detail.StartsWith("Check JS",StringComparison.Ordinal)) return "syntax-or-entry";
            if (detail.Contains("TimeoutException",StringComparison.Ordinal)) return "timeout";
            if (!detail.StartsWith("Actual JSON: ",StringComparison.Ordinal))
                return detail.StartsWith("Returned undefined",StringComparison.Ordinal) ? "undefined" : "execution";
            return t.Expected.ValueKind switch {
                JsonValueKind.True=>"false-negative", JsonValueKind.False=>"false-positive",
                JsonValueKind.Number=>"numeric", JsonValueKind.Array=>"sequence",
                JsonValueKind.String=>"text", _=>"structure"
            };
        }

        internal static string Shape(HarnessBehavior t)
        {
            var v=t.Input;
            if(v.ValueKind==JsonValueKind.String)
            {
                var s=v.GetString()!;
                return "string/"+(s.Length==0 ? "empty" : s.Any(c=>c>127) ? "unicode" :
                    s.Any(char.IsWhiteSpace) ? "whitespace" : new string(s.Where(c=>!char.IsLetterOrDigit(c)).Distinct().Order().Take(8).ToArray()));
            }
            if(v.ValueKind==JsonValueKind.Object)
                return "object/"+string.Join(",",v.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal).Take(8));
            if(v.ValueKind==JsonValueKind.Array) return "array/"+string.Join(",",v.EnumerateArray().Select(x=>x.ValueKind).Distinct().Order());
            return v.ValueKind.ToString();
        }

        internal static bool Passes(string source,HarnessBehavior[] rows,CancellationToken ct)
        {
            var files=new Dictionary<string,string>{{rows[0].Module,source}};
            return rows.All(t=>Pass(files,t,ct));
        }

        // Recover a proportional mapping from a high-resolution anchor. Refuse the hypothesis
        // unless the remaining observations, including distinct nonzero inputs, agree in Jint.
        internal static HarnessRepairPreview Fit(HarnessBehavior[] rows,CancellationToken ct)
        {
            HarnessRepairPreview none=new(null,null,[]);
            if(rows.Length<6 || rows.Any(t=>t.Input.ValueKind!=JsonValueKind.Number ||
               t.Expected.ValueKind!=JsonValueKind.Number || !t.Input.TryGetDouble(out var x) ||
               !t.Expected.TryGetDouble(out var y) || !double.IsFinite(x) || !double.IsFinite(y))) return none;
            if(rows.Select(t=>t.Input.GetDouble()).Distinct().Count(x=>x!=0)<5) return none;
            var anchor=rows.MaxBy(t=>Math.Abs(t.Input.GetDouble()))!;
            double scale=anchor.Expected.GetDouble()/anchor.Input.GetDouble();
            if(!double.IsFinite(scale)||scale==0) return none;
            string k=scale.ToString("R",CultureInfo.InvariantCulture);
            var name=anchor.Module[..^3];
            var fits=new List<string>();
            for(int digits=0;digits<=12;digits++)
            {
                string js=$"function {name}(x){{return Number((x*{k}).toFixed({digits}))}}";
                if(Passes(js,rows,ct)) fits.Add(js);
                if(fits.Count>1) return none;
            }
            return fits.Count==1 ? new(fits[0],"proportional-round",[]) : none;
        }

        internal static HarnessRepairPreview Draft(HarnessBehavior[] rows,HarnessRepairObservation[] records,CancellationToken ct)
        {
            var candidates=records.Where(r=>r.Rule=="proportional-round" &&
                r.Signatures?.Contains("numeric:"+Hash(JsonValueKind.Number.ToString()))==true).ToArray();
            if(candidates.Length>=2 && Fit(rows,ct) is {Source:not null} draft)
                return draft with { EvidenceIds=candidates.Select(r=>r.EvidenceId).ToArray() };
            return new(null,null,[]);
        }

        // One-site counterfactuals. A suggested patch must satisfy every shared check,
        // including all previously passing cases. Never use private scoring rows.
        internal static string? Locate(Submission attempt,HarnessBehavior[] rows,CancellationToken ct)
        {
            var source=attempt.Source!;
            if(source.Length>16384 || attempt.Failures.Count==0) return null;
            var found=new List<string>();
            var variants=new Dictionary<string,string>{
                ["<"]="<=",[">"]=">=",["<="]="<",[">="]=">",["==="]="!==",["!=="]="===",
                ["Math.floor"]="Math.ceil",["Math.ceil"]="Math.floor",["Math.round"]="Math.floor"
            };
            var watch=System.Diagnostics.Stopwatch.StartNew();
            // For numeric mismatches also test a single scale literal. The calibrated value
            // comes exclusively from the current public rows; no coefficient crosses tasks.
            string? coefficient=null;
            if(attempt.Failures.All(f=>f.Cause=="numeric") && Fit(rows,ct).Source is {} fitted)
                coefficient=fitted.Split("x*")[1].Split(')')[0];
            foreach(Match hit in Regex.Matches(source,@"Math\.(?:floor|ceil|round)|===|!==|(?<![<>=])[<>]=?(?![<>])|(?<![\w.])\d+\.\d+(?:[eE][+-]?\d+)?(?![\w.])"))
            {
                if(attempt.Edits.Count==12 || watch.ElapsedMilliseconds>750) return null;
                bool numeric=!variants.TryGetValue(hit.Value,out var after);
                if(numeric) after=coefficient;
                if(after==null || after==hit.Value) continue;
                var changed=source[..hit.Index]+after+source[(hit.Index+hit.Length)..];
                var files=new Dictionary<string,string>{{rows[0].Module,changed}};
                var failed=Enumerable.Range(0,rows.Length).Where(i=>!Pass(files,rows[i],ct)).ToArray();
                attempt.Edits.Add(new(numeric?"coefficient":"operator",hit.Index,hit.Value,after,failed));
                if(failed.Length!=0) continue;
                int start=Math.Max(0,hit.Index-16),end=Math.Min(source.Length,hit.Index+hit.Length+16);
                var patch="@@"+JsonSerializer.Serialize(new[]{source[start..end],source[start..hit.Index]+after+source[(hit.Index+hit.Length)..end]});
                if(Repair.Apply(source,patch)==changed) found.Add(patch);
            }
            return found.Count==1 ? found[0] : null;
        }
    }
}
