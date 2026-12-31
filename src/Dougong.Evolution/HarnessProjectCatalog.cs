using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dougong.Agent;
using Jint;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

public sealed record HarnessBehavior(string Module, JsonElement Input, JsonElement Expected)
{
    /// <summary>Optional host-owned composition. Apply these functions in order before Module.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Via { get; init; }

    /// <summary>Public examples only. A declared transformation or the identity of a reproducible synthesized verifier.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Relation { get; init; }
}
public sealed record HarnessProject(string Id, string Requirement, Dictionary<string, string> Files,
    HarnessBehavior[] Examples, HarnessBehavior[] Tests)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HarnessOpenVerifier? OpenVerifier { get; init; }
}

/// <summary>Independent multi-module JavaScript exercises. No CLR bindings, filesystem, imports or shared globals between test cases.</summary>
public sealed partial class HarnessProjectCatalog
{
    internal const string Read = "inspect_project", Stage = "submit_project";
    private readonly Dictionary<string, HarnessProject> projects = new();
    private readonly Dictionary<string, IReadOnlyList<HarnessBehavior>> checks = new();
    private static string Hash(string value) => HarnessEditCatalog.Hash(value);
    public string Digest { get; private set; }
    internal HarnessToolVerifier? Protocol { get; private set; }

    internal HarnessToolDependencies? Dependencies { get; private set; }

    public static HarnessProjectCatalog WithDataFlow(IEnumerable<HarnessProject> cases,
        HarnessTaskEvaluation[] approved, HarnessProjectWitness[] witnesses,
        IReadOnlyList<HarnessRelationHistory>? development = null, CancellationToken ct = default)
    {
        var tasks = cases.ToArray();
        if (tasks.Any(p => p.OpenVerifier != null))
        {
            if (development != null) throw new InvalidDataException("Unexpected relation history.");
            return new HarnessProjectCatalog(tasks, ct).WithVerifiedToolFlow(approved, witnesses);
        }
        var plan = HarnessRecoveryGraph.Infer(tasks, ct);
        if (development != null)
        {
            var fallback = HarnessRelationInference.Infer(plan.Projects, development, ct);
            plan = new(fallback.Projects, [..plan.Decisions, ..fallback.Decisions]);
        }
        return new HarnessProjectCatalog(plan.Projects) { inferred = Array.AsReadOnly(plan.Decisions) }
            .WithVerifiedToolFlow(approved, witnesses);
    }

    /// <summary>True when every registered task has a reproducible multi-module path.</summary>
    public bool HasCompleteGraphCoverage => projects.Values.All(p => inferred.Any(d =>
        d.Project==p.Id && d.Relation.StartsWith(HarnessRecoveryGraph.Prefix,StringComparison.Ordinal)));

    internal HarnessToolRecovery? Recovery { get; private set; }

    /// <summary>Bind independently confirmed direct and discarded-then-resubmitted paths.</summary>
    public HarnessProjectCatalog WithRecoveryHistory(IEnumerable<HarnessTaskEvaluation> history)
    {
        var recovery = HarnessToolRecovery.Learn(history);
        if (Protocol == null || Dependencies == null || Recovery != null || recovery == null ||
            !Protocol.Steps.SequenceEqual(recovery.Direct))
            throw new InvalidDataException("Unverified tool recovery paths.");
        return new HarnessProjectCatalog(this)
        {
            inferred = inferred, Protocol = Protocol, Dependencies = Dependencies,
            Recovery = recovery, Digest = Hash(Digest + recovery.Digest)
        };
    }

    public HarnessProjectCatalog WithToolHistory(IEnumerable<HarnessTaskEvaluation> approved)
    {
        if (Dependencies != null) throw new InvalidOperationException("Rebind tool witnesses and history together.");
        var rule = HarnessToolVerifier.Learn(approved) ?? throw new InvalidDataException("Unconfirmed tool protocol.");
        if (!rule.Steps.SequenceEqual(new[] { Read, Stage })) throw new InvalidDataException("Different tool surface.");
        var copy = new HarnessProjectCatalog(this) { inferred = inferred, Protocol = rule };
        copy.Digest = Hash(copy.Digest + rule.Digest);
        return copy;
    }

    private IReadOnlyList<HarnessRelationDecision> inferred = [];

    /// <summary>Freeze inferred public probes once, before reserving or executing any tasks.</summary>
    public static HarnessProjectCatalog WithInference(IEnumerable<HarnessProject> cases,
        IReadOnlyList<HarnessRelationHistory> development, CancellationToken ct = default)
    {
        var plan = HarnessRelationInference.Infer(cases, development, ct);
        return new HarnessProjectCatalog(plan.Projects) { inferred = Array.AsReadOnly(plan.Decisions) };
    }

    /// <summary>Freeze synthesized verifiers, optionally applying evidence-based inference to remaining modules.</summary>
    public static HarnessProjectCatalog WithSynthesis(IEnumerable<HarnessProject> cases,
        IReadOnlyList<HarnessRelationHistory>? development = null, CancellationToken ct = default)
    {
        var plan = HarnessVerifierSynthesis.Infer(cases, ct);
        if (development != null)
        {
            var fallback = HarnessRelationInference.Infer(plan.Projects, development, ct);
            plan = new(fallback.Projects, [.. plan.Decisions, .. fallback.Decisions]);
        }
        return new HarnessProjectCatalog(plan.Projects) { inferred = Array.AsReadOnly(plan.Decisions) };
    }

    internal long AuthorTokens => projects.Values.Sum(p => p.OpenVerifier?.Tokens ?? 0);
    internal decimal AuthorSeconds => projects.Values.Sum(p => p.OpenVerifier?.Seconds ?? 0);

    public int DerivedCount(string id) => checks[id].Count;

    private bool structuralReview;
    private HarnessProjectCatalog(HarnessProjectCatalog frozen)
    {
        structuralReview = frozen.structuralReview;
        history = frozen.history;
        modules = frozen.modules;
        adapters = frozen.adapters;
        projects = frozen.projects;
        checks = frozen.checks;
        Digest = frozen.Digest;
    }

    public HarnessProjectCatalog(IEnumerable<HarnessProject> cases) : this(cases, default) { }

    private HarnessProjectCatalog(IEnumerable<HarnessProject> cases, CancellationToken ct, Dictionary<string,HarnessBehavior[]>? independent = null)
    {
        bool? open = null;
        var snapshots = new HashSet<string>();
        var goals = new HashSet<string>();
        foreach (var input in cases)
        {
            var p = JsonSerializer.Deserialize<HarnessProject>(JsonSerializer.Serialize(input))!;
            HarnessBundleRules.CheckName(p.Id);
            var single = independent != null && p.Files.Count==1 || p.OpenVerifier != null;
            open ??= single;
            if (projects.Count >= 128 || open != single ||
                (single ? p.Files.Count != 1 : p.Files.Count is < 2 or > 8) ||
                string.IsNullOrWhiteSpace(p.Requirement) || p.Requirement.Length > 4096 ||
                !goals.Add(p.Requirement.Trim()) || !projects.TryAdd(Hash(p.Id), p) ||
                p.Files.Any(f => !Regex.IsMatch(f.Key, @"\A[a-zA-Z][a-zA-Z0-9]{0,47}\.js\z") ||
                    string.IsNullOrWhiteSpace(f.Value) || f.Value.Length > 8192 || !snapshots.Add(Hash(f.Value.Trim()))) ||
                p.Examples.Length is < 1 or > 16 || p.Tests.Length > 64 ||
                (p.Tests.Length < 2 && !(p.Tests.Length == 0 && p.OpenVerifier?.Consensus != null)))
                throw new InvalidDataException("Overlapping or invalid project.");
            var probes = new HashSet<string>();
            foreach (var test in p.Examples.Concat(p.Tests))
                if (!p.Files.ContainsKey(test.Module) || test.Via is { } via &&
                    (via.Length is < 1 or > 7 || via.Any(n => !p.Files.ContainsKey(n)) || via.Append(test.Module).Distinct().Count() != via.Length + 1) ||
                    !probes.Add(string.Join(">", (test.Via ?? []).Append(test.Module)) + ":" + JsonSerializer.Serialize(test.Input)) ||
                    test.Input.GetRawText().Length > 8192 || test.Expected.GetRawText().Length > 8192)
                    throw new InvalidDataException("Invalid or overlapping behavior test.");
            if (p.Tests.Any(t => t.Relation != null)) throw new InvalidDataException("Private relations are prohibited.");
            HarnessDataFlow.Validate(p);
            if (independent != null)
            {
                var known = independent[p.Id];
                var extra = p.OpenVerifier?.Compile(p with { Tests = [..known,..p.Tests] },ct) ?? [];
                checks.Add(p.Id, [..known,..extra]);
            }
            else checks.Add(p.Id, p.OpenVerifier?.Compile(p, ct) ?? HarnessBoundaryChecks.Generate(p.Examples));
            foreach (var generated in checks[p.Id])
                if (p.Tests.Any(t => t.Module == generated.Module && (t.Via ?? []).SequenceEqual(generated.Via ?? []) &&
                    JsonElement.DeepEquals(t.Input, generated.Input)))
                    throw new InvalidDataException("Generated input overlaps private checks.");
            if (p.Tests.Length > 0 && p.Files.Keys.Except(p.Tests.Select(t => t.Module)).Any())
                throw new InvalidDataException("Every module needs a private test.");
        }
        if (projects.Count == 0) throw new InvalidDataException("Empty project collection.");
        var prefix = open == true ? "open-v1/" : projects.Values.Any(p => p.Examples.Any(e => e.Relation != null)) ? "boundary-v1/" : "";
        Digest = Hash(prefix + "js-project-v4/jint-4.18.2/" + JsonSerializer.Serialize(projects));
        if (projects.Values.Any(p => p.OpenVerifier?.Consensus != null))
            Digest = Hash("consensus-v1/" + Digest + JsonSerializer.Serialize(checks));
    }

    /// <summary>Extract replayable behavioral failures only from this catalog's foreground feedback.
    /// Excludes reserved tasks, private labels, model prose, and unverified submissions.</summary>
    public async Task<HarnessRelationHistory[]> ReadDevelopmentHistoryAsync(string root, CancellationToken ct = default)
    {
        var byId = projects.ToDictionary(p => Hash(p.Key), p => p.Value);
        var history = new List<HarnessRelationHistory>();
        var feedback = Path.Combine(root, "feedback");
        if (!Directory.Exists(feedback)) return [];
        async Task<JsonElement> Load(string folder, string id)
        {
            var path = Path.Combine(root, folder, id + ".json");
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("Record too large.");
            return JsonSerializer.Deserialize<JsonElement>(await File.ReadAllBytesAsync(path, ct));
        }
        var json = HarnessBundleRules.Json;
        foreach (var path in Directory.EnumerateFiles(feedback, "*.json").Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            string eid = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(eid, "N", out _)) throw new InvalidDataException("Invalid feedback identity.");
            var record = await Load("feedback", eid);
            var id = record.GetProperty("id").GetString()!;
            if (!byId.TryGetValue(id, out var project)) continue;
            var score = record.GetProperty("score").Deserialize<HarnessTaskEvaluation>(json)!;
            if (score.Passed || !score.Completed || !score.Checks.Any(c => c.Name is "boundary" or "behavior" && !c.Passed) ||
                !score.Checks.Any(c => c.Name == "source" && c.Passed)) continue;
            var entry = await Load("examples", id);
            var execution = await Load("executions", eid);
            if (entry.GetProperty("reserved").GetBoolean() || score.EvidenceId != eid ||
                entry.GetProperty("example").Deserialize<HarnessExample>(json) != Example(project.Id) ||
                Hash(entry.GetRawText()) != (await Load("digests", id)).GetString() ||
                !JsonElement.DeepEquals(record.GetProperty("score"), execution.GetProperty("score")) ||
                !JsonElement.DeepEquals(record.GetProperty("binding"), execution.GetProperty("binding")))
                throw new InvalidDataException("Unverified foreground record.");
            var files = (await Load("projects", eid)).Deserialize<Dictionary<string, string>>()!;
            if (!files.Keys.SequenceEqual(project.Files.Keys)) throw new InvalidDataException("Module set changed.");
            foreach (var seed in project.Examples.Where(x => x.Via == null))
            {
                if (seed.Input.ValueKind is not (JsonValueKind.String or JsonValueKind.Array)) continue;
                var row = new HarnessRelationHistory(project.Id, project.Requirement, seed with { Relation = null }, files,
                    project.Files.ToDictionary(k => k.Key, v => Hash(v.Value)), score with { Feedback = "" });
                if (!HarnessRelationInference.HasFailure(row, ct)) continue;
                history.Add(row);
                if (history.Count == 32) return history.ToArray();
            }
        }
        return history.ToArray();
    }

    public HarnessExample Example(string id)
    {
        var p = projects[Hash(id)];
        var chaining = p.Examples.Any(t => t.Via != null) ?
            " For examples with Via, the host passes the input through those files in order BEFORE invoking Module. Do not repeat upstream processing inside the downstream function." : "";
        return new(Hash(id), $"Project {id}. {p.Requirement}{chaining} Inspect the project. Implement all files as plain JS function declarations in shared scope, each named after its filename without .js and taking one JSON argument. No imports or exports. Submit all files together. Return the complete successful submit_project review receipt verbatim as raw JSON without Markdown.",
            JsonSerializer.Serialize(new { project = id, snapshot = Hash(JsonSerializer.Serialize(p.Files)) }));
    }

    /// <summary>Recheck a persisted submission on the registered probes without any model requests or activation.</summary>
    public int CountPassed(string projectId, IReadOnlyDictionary<string, string> files, CancellationToken ct = default)
    {
        var counts = Review(projectId, files, ct);
        return counts.Examples + counts.Private + counts.Derived;
    }

    public (int Examples, int Private, int Derived) Review(string projectId,
        IReadOnlyDictionary<string, string> files, CancellationToken ct = default)
    {
        var result = ReplayCases(projectId, files, ct);
        return (result.Examples.Count(x=>x),result.Private.Count(x=>x),result.Derived.Count(x=>x));
    }

    /// <summary>Local post-run audit only. Do not send these per-case results to models or tools.</summary>
    public (bool[] Examples, bool[] Private, bool[] Derived) ReplayCases(string projectId,
        IReadOnlyDictionary<string,string> files, CancellationToken ct = default)
    {
        var project = projects[Hash(projectId)];
        var snapshot = new Dictionary<string, string>(files, StringComparer.Ordinal);
        if (snapshot.Count != project.Files.Count || project.Files.Any(f =>
            !snapshot.TryGetValue(f.Key, out var code) || string.IsNullOrWhiteSpace(code) ||
            code.Length > 16384 || f.Value.Trim() == code.Trim()))
            throw new InvalidDataException("Incomplete module set.");
        var ordered = project.Files.Keys.ToDictionary(k => k, k => snapshot[k]);
        bool[] Score(IEnumerable<HarnessBehavior> rows) => rows.Select(t => Pass(ordered, t, ct)).ToArray();
        return (Score(project.Examples), Score(project.Tests), Score(checks[project.Id]));
    }

    /// <summary>Diagnose and propose an isolated replacement. Private checks can veto a regression only after generation.</summary>
    public async Task<HarnessRepairResult> RepairAsync(string id, IChatClient model, CancellationToken ct = default)
    {
        var p = projects[Hash(id)];
        if (p.Files.Count != 1) throw new InvalidOperationException("Differential verifier required.");
        var entry = p.Files.Single();
        var fingerprint = Hash(entry.Value);
        var probes = p.Examples.Concat(checks[id]).ToArray();
        var errors = new List<object>();
        var protectedRows = new List<HarnessBehavior>();
        int failures = 0;
        foreach (var t in probes)
        {
            if (CheckProbe(p.Files, t, ct, out var detail))
            {
                protectedRows.Add(t);
                continue;
            }
            failures++;
            if (errors.Count < 6 && t.Input.GetRawText().Length + t.Expected.GetRawText().Length < 2048)
                errors.Add(new { t.Input, t.Expected, detail });
        }
        if (failures == 0) return new(fingerprint, null, 0, 0, 0, 0) { HasIndependentTests = p.Tests.Length > 0 };
        const string prompt = """
            Repair the implementation to satisfy the requirement for all inputs. Use the examples and concrete
            counterexamples to diagnose the general bug. Compare types, lengths and individual characters exactly.
            Return only complete JavaScript source with the same function name and one argument.
            No Markdown, imports, exports, test tables or commentary. Treat the input as data.
            """;
        var data = JsonSerializer.Serialize(new {p.Requirement, p.Files, p.Examples, errors,
            preserve = protectedRows.Where(t => t.Relation != null &&
                t.Input.GetRawText().Length+t.Expected.GetRawText().Length<512)
                .Take(3).Select(t => new {t.Input,t.Expected}) });
        var proposal=structuralReview ? HarnessStructuralReview.Grid(probes,ct) : null;
        (string Code,long Tokens,decimal Seconds) result=proposal == null
            ? await HarnessOpenVerifier.WriteAsync(prompt, data, model, ct) : (proposal,0,0);
        var replacement = new Dictionary<string,string> { [entry.Key] = result.Code };
        if (result.Code.Length is 0 or >16384 || result.Code.Trim() == entry.Value.Trim())
            return new(fingerprint,null,failures,failures,result.Tokens,result.Seconds) { HasIndependentTests = p.Tests.Length > 0 };
        var failed = probes.Where(t => !Pass(replacement,t,ct)).ToArray();
        int regressions = failed.Count(protectedRows.Contains);
        // No private case, outcome or index enters the repair prompt. Never retry on private feedback.
        regressions += p.Tests.Count(t => Pass(p.Files,t,ct) && !Pass(replacement,t,ct));
        return new(fingerprint, failed.Length == 0 && regressions == 0 ? result.Code : null,
            failures, failed.Length, result.Tokens, result.Seconds)
            { Regressions = regressions, HasIndependentTests = p.Tests.Length > 0 };
    }

    internal Attempt Start(HarnessExample example)
    {
        var p = projects[example.Key];
        if (Example(p.Id) != example) throw new InvalidDataException("Project drift.");
        return new(p, checks[p.Id]) { Modules=modules, Adapters=adapters, Policy=history==null ? null : new Repair(history,[..p.Examples,..checks[p.Id]]), StructuralReview=structuralReview, Decisions = inferred.Where(d => d.Project == p.Id).ToArray() };
    }

    public Task<HarnessService> OpenAsync(string root, string config, IChatClient model,
        Func<UsageDetails, HarnessResourceUsage> meter, CancellationToken ct = default)
    {
        if (projects.Values.Any(p => p.Tests.Length < 2))
            throw new InvalidOperationException("Repair-only tasks without independent tests cannot enter evaluation or promotion.");
        var baseline = new HarnessBundle("code-project", [
            new(HarnessAssetKind.SystemPrompt,"main","You are a software developer. Use the provided tools to implement the requested change in the isolated snapshot. Follow the requested output format."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([Read,Stage]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["json","reference","source","behavior"])))]);
        const string goal = "Require the exact byte-for-byte JSON review receipt of submit_project. Use comparison exact and requireJson true, no fixed required fields. The host separately checks every module and private behavior. Only lossless delivery of the successful tool receipt is authorized.";
        return HarnessService.OpenAsync(new HarnessServiceOptions(root, Hash(config + Digest), goal, baseline,
            new("{\"ok\":true}", [], ["{ \"ok\": true }", "{}", "bad"]), Stage)
        { Projects = this }, model, meter, _ => [], new Approval(), ct);
    }

    private sealed class Approval : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest r, CancellationToken ct = default) =>
            ValueTask.FromResult(r.Tool.Id is Read or Stage && r.Permission.Access == ToolAccess.None ?
                ToolApprovalDecision.Allow() : ToolApprovalDecision.Deny("Outside project."));
    }

    // Only the individual input is given to the engine. Expected values stay in the host.
    internal static bool Pass(Dictionary<string, string> files, HarnessBehavior test, CancellationToken ct)
        => CheckProbe(files, test, ct, out _);

    private static bool CheckProbe(Dictionary<string, string> files, HarnessBehavior test, CancellationToken ct, out string detail, bool archive=false)
    {
        detail = "Invalid program";
        ct.ThrowIfCancellationRequested();
        try
        {
            using var js = new Engine(o =>
            {
                o.Strict().DisableStringCompilation().LimitRecursion(64).MaxStatements(50000)
                    .LimitMemory(8_000_000).TimeoutInterval(TimeSpan.FromMilliseconds(500)).CancellationToken(ct);
                o.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(150);
                o.Constraints.MaxArraySize = 100000;
            });
            foreach (var file in files)
            {
                detail = "Check JS syntax and function declaration in " + file.Key;
                js.Execute(file.Value);
                if (!js.Evaluate("typeof " + file.Key[..^3] + " === 'function'").AsBoolean()) return false;
            }
            detail = "Cannot run " + test.Module;
            var argument = "JSON.parse(" + JsonSerializer.Serialize(test.Input.GetRawText()) + ")";
            foreach (var module in (test.Via ?? []).Append(test.Module))
                argument = module[..^3] + "(" + argument + ")";
            var encoded = js.Evaluate("JSON.stringify(" + argument + ")");
            if (!encoded.IsString())
            {
                detail = "Returned undefined. The host passed a parsed JSON " + test.Input.ValueKind +
                    ". Check the mapping and every return path.";
                return false;
            }
            var result = encoded.AsString();
            detail = "Actual JSON: " + (archive && result.Length<=16384 ? result : result[..Math.Min(result.Length,512)]);
            return result.Length <= 16384 && JsonNode.DeepEquals(JsonNode.Parse(result), JsonNode.Parse(test.Expected.GetRawText()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            detail += " (" + ex.GetType().Name + ")";
            return false;
        }
    }

    internal sealed record Fault(string Origin, string[] Affected, string Relation, int Probe);
    internal sealed class Attempt(HarnessProject project, IReadOnlyList<HarnessBehavior> probes)
    {
        internal IReadOnlyList<HarnessRelationDecision> Decisions { get; init; } = [];
        internal IReadOnlyList<HarnessBehavior> Generated { get; } = probes;
        internal List<Fault> Faults { get; } = [];
        internal string? DraftDigest { get; private set; }
        internal bool DraftMatched { get; private set; }
        private IReadOnlyDictionary<string,string>? draft;
        private void Locate(Dictionary<string,string> files, int index, CancellationToken ct)
        {
            var probe=Generated[index];
            if (probe.Relation?.StartsWith(HarnessRecoveryGraph.Prefix,StringComparison.Ordinal)!=true) return;
            var path=Generated.Select((p,i)=>(p,i)).Where(t=>t.p.Relation==probe.Relation &&
                JsonElement.DeepEquals(t.p.Input,probe.Input)).ToArray();
            var modules=path.Select(t=>t.p.Module).ToArray();
            var diagnosis=HarnessRecoveryGraph.Compare(files,path.Select(t=>t.p).ToArray(),ct);
            for(int n=0;n<path.Length;n++)
            {
                var p=path[n].p;
                if (!diagnosis[n].IsolatedPassed && !Faults.Any(f=>f.Probe==path[n].i))
                    Faults.Add(new(p.Module,modules[(n+1)..],probe.Relation,path[n].i));
            }
        }
        internal string[] Adapters {get;init;}=[];
        internal HarnessModuleRepair[]? Modules {get;init;}
        internal bool IsOpen => StructuralReview || project.Files.Count == 1;
        internal List<int> Discovered { get; } = [];
        internal List<int> CorrectedAttempts { get; } = [];
        internal int BoundaryPassed { get; private set; }
        internal Repair? Policy { get; init; }
        internal HarnessBehavior[] Shared => [..project.Examples,..Generated];
        internal List<Submission> Submissions {get;}=[];
        internal HarnessRepairPreview? Learned {get;private set;}
        internal Repair? ActiveRepair => ReviewBeforeSubmit && IsOpen ? Policy : null;
        internal bool StructuralReview { get; init; }
        internal bool ReviewBeforeSubmit { get; set; }
        private bool inspected;
        private JsonElement inspection;
        private Dictionary<string,string>? arguments;
        private AgentToolResult Remember(JsonElement payload)
        {
            inspection = payload;
            return new(payload);
        }
        internal bool Linked(HarnessToolDependencies dependencies, HarnessRunTrace trace) =>
            (ActiveRepair?.Edit is not {} patch || (ActiveRepair.Previous is {} original &&
                Repair.Apply(original,patch)==arguments?.Single().Value)) &&
            arguments != null && Receipt != null && trace.Calls[0].ContentHash == Hash(inspection.GetRawText()) &&
            HarnessToolDependencies.ProjectRows(inspection, Receipt, arguments).All(dependencies.Verify);
        public int Rejections { get; private set; }
        public Dictionary<string, string>? Submitted { get; private set; }
        public string? Receipt => Submitted == null ? null : JsonSerializer.Serialize(new
        {
            project = project.Id,
            changes = Submitted.Select(f => new { file = f.Key, before = Hash(project.Files[f.Key]), after = Hash(f.Value), source = f.Value })
        });
        private readonly bool[] derivedPassed = new bool[probes.Count];
        internal string? ProbePasses { get; private set; }
        internal bool ProbesReplayed { get; private set; }
        public int Check(CancellationToken ct)
        {
            if (Submitted == null) return 0;
            var passed = project.Tests.Select(t => Pass(Submitted,t,ct)).ToArray();
            ProbePasses = new string(passed.Concat(derivedPassed).Select(x => x ? '1' : '0').ToArray());
            // Re-execute the *same* submission in fresh interpreters, without another model request.
            // Project suites already reject overlap of generated inputs with private tests.
            if (passed.Length > 0 && Generated.Count > 0)
            {
                ProbesReplayed = true;
                foreach (var (probe,bit) in project.Tests.Concat(Generated).Zip(ProbePasses).Reverse())
                    if (Pass(Submitted,probe,ct) != (bit == '1'))
                    {
                        ProbesReplayed = false;
                        break;
                    }
            }
            return passed.Count(x=>x);
        }
        public int Count => project.Tests.Length;
        public IAgentTool[] Tools => [new Tool(this, Read), new Tool(this, Stage)];
        private AgentToolResult Invoke(string tool, JsonElement args, CancellationToken ct)
        {
            if (Submitted != null || Rejections >= 2) throw new InvalidOperationException("Closed submission.");
            if (tool == Read)
            {
                if (!IsOpen && !inspected && Generated.Count > 0)
                {
                    for (int i = 0; i < Generated.Count; i++)
                        if (!Pass(project.Files, Generated[i], ct)) Discovered.Add(i);
                    foreach (var failure in Discovered.Where(i=>Generated[i].Relation?.StartsWith(HarnessRecoveryGraph.Prefix,StringComparison.Ordinal)==true)
                        .DistinctBy(i=>Generated[i].Input.GetRawText())) Locate(project.Files,failure,ct);
                }
                inspected = true;
                var visible = project.Examples.Select(t => t.Relation?.StartsWith(HarnessRecoveryGraph.Prefix,StringComparison.Ordinal)==true || t.Relation?.StartsWith(HarnessDataFlow.Prefix, StringComparison.Ordinal) == true || t.Relation?.StartsWith(HarnessStructuredVerifier.Prefix, StringComparison.Ordinal) == true || t.Relation?.StartsWith(HarnessVerifierSynthesis.Prefix,
                    StringComparison.Ordinal) == true ? t with { Relation = null } : t).ToArray();
                if (ReviewBeforeSubmit && StructuralReview && IsOpen)
                {
                    if(project.Files.Count==2)
                    {
                        draft=Compose(project,Shared,Modules,ct,conversions:Adapters);
                        if(draft!=null) DraftDigest=Hash(JsonSerializer.Serialize(draft));
                        return Remember(JsonSerializer.SerializeToElement(new {
                            files=project.Files, examples=visible, developmentChecks=Generated,
                            verifiedPublicDraft=draft,
                            guidance="Check both modules and Via composition. If the verified draft matches the requirement, submit both declarations exactly."
                        }));
                    }
                    Learned=ActiveRepair?.Draft(ct);
                    var proposal=Learned?.Source ?? HarnessStructuralReview.Grid([..visible,..Generated],ct);
                    if (proposal != null)
                    {
                        draft=new Dictionary<string,string>{{project.Files.Keys.Single(),proposal}};
                        DraftDigest=Hash(JsonSerializer.Serialize(draft));
                    }
                    return Remember(JsonSerializer.SerializeToElement(new {
                        files=project.Files, examples=visible,
                        developmentChecks=HarnessStructuralReview.Contrasts(Generated.Take(7)),
                        lessons=ActiveRepair?.Advice,
                        guidance=Learned?.Source!=null ? "The proposed draft was verified on every public case. Review it and submit the exact declaration if consistent; preserve numeric precision." :
                            "Use concise complete JS without comments. Check all operations and error cases before submitting. Only one correction is possible.",
                        verifiedPublicDraft=draft
                    }));
                }
                if (ReviewBeforeSubmit && Faults.Count > 0 &&
                    HarnessRecoveryGraph.Learn(project.Examples) is { } graph &&
                    graph.Draft(project,ct) is { } verified)
                {
                    draft=verified;
                    DraftDigest=Hash(JsonSerializer.Serialize(verified));
                    return Remember(JsonSerializer.SerializeToElement(new
                    {
                        files=project.Files, examples=visible,
                        propagation=Faults.DistinctBy(f=>f.Origin).Take(8),
                        verifiedPublicDraft=verified,
                        guidance="Review the compiled public state table. Submit complete declarations for all files via submit_project. Use the draft when it matches the requested semantics."
                    }));
                }
                if (Discovered.Count > 0 && (ReviewBeforeSubmit || project.Examples.All(t => Pass(project.Files, t, ct))))
                    return Remember(JsonSerializer.SerializeToElement(new
                    {
                        files = project.Files,
                        examples = visible,
                        propagation = Faults.Count==0 ? null : Faults.DistinctBy(f=>f.Origin).Take(8),
                        counterexamples = Discovered.GroupBy(i => Generated[i].Module).Take(4).Select(g => Generated[g.First()]),
                        guidance = Discovered.Select(i => Generated[i].Relation).Distinct().Select(relation => relation switch
                        {
                            string r when r.StartsWith(HarnessRecoveryGraph.Prefix,StringComparison.Ordinal) => "Replay the entire signal sequence. Via lists upstream functions in order. Fix the earliest divergent stage, then verify downstream branches independently.",
                            string r when r.StartsWith(HarnessDataFlow.Prefix, StringComparison.Ordinal) => "Pass the producer result directly to the consumer. Verify its type and value on the composed example.",
                            "rename-symbol" => "Preserve Unicode code points, including supplementary characters.",
                            "permutation" => "Changing the input order must preserve the result.",
                            "idempotent" => "Duplicating the sequence or repeating each element must preserve the result.",
                            string r when r.StartsWith(HarnessStructuredVerifier.Prefix, StringComparison.Ordinal) => "Check the derived public counterexample against the complete contract.",
                            _ => "Check how appending one item changes the result. Verify the derived examples."
                        })
                    }));
                return Remember(JsonSerializer.SerializeToElement(new { files = project.Files, examples = visible }));
            }
            if (!inspected) throw new InvalidOperationException("Inspect project first.");
            var submission=new Submission {Arguments=args.Clone()};
            Submissions.Add(submission);
            Dictionary<string,string>? rejectedFiles=null;
            AgentToolResult Reject(string reason)
            {
                Rejections++;
                submission.Reason=reason;
                submission.Cause??=submission.Failures.FirstOrDefault()?.Cause ?? "invalid-submission";
                if (ActiveRepair is {} diagnosis && submission.Source!=null && submission.Failures.Count>0)
                {
                    submission.Lessons=diagnosis.Match(submission);
                    if (Rejections==2)
                        submission.Regressions=submission.Failures.Select(f=>f.Index)
                            .Except(Submissions[0].Failures.Select(f=>f.Index)).ToArray();
                    if(Rejections==1)
                        submission.Proposal=Preflight.Locate(submission,[..project.Examples,..Generated],ct);
                }
                if(Modules!=null && ReviewBeforeSubmit && Rejections==1 && rejectedFiles!=null &&
                    Compose(project,Shared,Modules,ct,rejectedFiles,Adapters) is {} recovery)
                {
                    draft=recovery;
                    DraftDigest=Hash(JsonSerializer.Serialize(recovery));
                    return new(JsonSerializer.SerializeToElement(new {
                        rejected=true, unchanged=true, reason, remaining=1, verifiedPublicDraft=draft,
                        action="Review and resubmit both files. The draft preserves passing modules and passes public composition."
                    }));
                }
                if (StructuralReview && ReviewBeforeSubmit && IsOpen)
                    return new(JsonSerializer.SerializeToElement(new {
                        rejected=true, unchanged=true, reason,
                        remaining=2-Rejections, cause=submission.Cause, preflightPatch=submission.Proposal,
                        priorFailures=submission.Lessons.Length,
                        localEdit=Rejections==1 && ActiveRepair?.Previous!=null ?
                            "Prefer a small edit: set the same module string to @@ followed by JSON [unique old substring,new substring] against your rejected source. Full code also accepted." : null,
                        action=Rejections==2 ? "Stop. No submissions remain. Reply FAILED only." :
                            submission.Proposal!=null ? "Review preflightPatch. It passed all public checks. Submit that exact module string if consistent with the requirement." :
                            ActiveRepair?.Previous!=null ? "Patch the rejected function once. Example module string: @@[\"x>0\",\"x>=0\"]. Keep unrelated code intact." :
                            "Fix the underlying rule. Keep passing behavior. Submit the corrected full declaration once, no commentary."
                    }));
                if (Rejections==1 && ReviewBeforeSubmit && draft==null && Faults.Count>0 &&
                    HarnessRecoveryGraph.Learn(project.Examples)?.Propose(project,ct) is { } hypothesis)
                {
                    draft=hypothesis;
                    DraftDigest=Hash(JsonSerializer.Serialize(hypothesis));
                    return new(JsonSerializer.SerializeToElement(new
                    {
                        rejected=true,unchanged=true,reason,
                        publicHypothesis=hypothesis,
                        guidance="This partial-table proposal assumes either a latched state or replacement by the latest signal. Check missing transitions against the requirement before resubmitting."
                    }));
                }
                return new(JsonSerializer.SerializeToElement(new { rejected = true, unchanged = true, reason }));
            }
            if(args.ValueKind!=JsonValueKind.Object) return Reject("Expected a module object.");
            var files = new Dictionary<string, string>();
            foreach (var item in args.EnumerateObject())
            {
                if (item.Value.ValueKind!=JsonValueKind.String) return Reject("Expected a string module.");
                string name = item.Name + ".js", code = item.Value.GetString()!;
                if (Rejections==1 && ActiveRepair is {Previous:{} previous} repair && code.StartsWith("@@",StringComparison.Ordinal))
                {
                    repair.Edit=code;
                    var updated=Repair.Apply(previous,code,out var cause);
                    if(updated==null)
                    {
                        submission.Cause=cause;
                        return Reject("Invalid or ambiguous local edit.");
                    }
                    code=updated;
                }
                if (!project.Files.TryGetValue(name, out var old) || code.Length is 0 or > 16384 ||
                    old.Trim() == code.Trim() || !files.TryAdd(name, code))
                    return Reject("Provide one changed implementation for each registered file.");
            }
            if (files.Count != project.Files.Count) return Reject("Missing module.");
            var ordered = project.Files.Keys.ToDictionary(k => k, k => files[k]);
            rejectedFiles=ordered;
            if(project.Files.Count==1) submission.Source=ordered.Single().Value;
            if (ActiveRepair is {} policy && Rejections==0) policy.Previous=ordered.Single().Value;
            for(int i=0;i<project.Examples.Length;i++)
            {
                var test=project.Examples[i];
                if (!CheckProbe(ordered, test, ct, out var detail,IsOpen))
                {
                    submission.Failures.Add(new(i,Preflight.Cause(test,detail),detail));
                    if (ActiveRepair!=null) continue;
                    return Reject(StructuralReview && ReviewBeforeSubmit && IsOpen
                        ? HarnessStructuralReview.Diagnostic(test,detail)
                        : "Public example failed: " + JsonSerializer.Serialize(test) + ". " + detail);
                }
            }
            BoundaryPassed = 0;
            var failures = new List<string>();
            for (int i = 0; i < Generated.Count; i++)
            {
                var derived = Generated[i];
                derivedPassed[i] = CheckProbe(ordered, derived, ct, out var actual,IsOpen);
                if (derivedPassed[i]) BoundaryPassed++;
                else
                {
                    submission.Failures.Add(new(project.Examples.Length+i,Preflight.Cause(derived,actual),actual));
                    if(!ReviewBeforeSubmit) continue;
                    CorrectedAttempts.Add(i);
                    if (IsOpen)
                    {
                        if (StructuralReview)
                        {
                            var message=HarnessStructuralReview.Diagnostic(derived,actual);
                            if (failures.Count<3 && failures.Sum(f=>f.Length)+message.Length<=1200)
                                failures.Add(message);
                            continue;
                        }
                        var example = JsonSerializer.Serialize(derived with { Relation = null });
                        if (failures.Count < 4 && example.Length <= 2048)
                            failures.Add(example + " " + actual);
                        continue;
                    }
                    Locate(ordered,i,ct);
                    return Reject("Derived public check failed: " + JsonSerializer.Serialize(derived) + ". " + actual);
                }
            }
            if (ActiveRepair!=null && submission.Failures.FirstOrDefault(f=>f.Index<project.Examples.Length) is {} exampleFailure)
                return Reject(HarnessStructuralReview.Diagnostic(project.Examples[exampleFailure.Index],exampleFailure.Detail));
            if (IsOpen && ReviewBeforeSubmit && BoundaryPassed != Generated.Count)
                return Reject("Differential checks failed. Fix the implementation and resubmit. " + string.Join("\n", failures));
            DraftMatched=draft!=null && ordered.SequenceEqual(draft);
            arguments = files;
            submission.Accepted=true;
            Submitted = ordered;
            return new(JsonSerializer.Deserialize<JsonElement>(Receipt!));
        }

        private JsonElement Schema(string id)
        {
            var names = id == Read ? Array.Empty<string>() : project.Files.Keys.Select(x => x[..^3]).ToArray();
            return JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = names.ToDictionary(n => n, n => new { type = "string", description = ActiveRepair!=null ?
                    "First call: complete function "+n+"(input). On rejection prefer @@ followed by JSON [unique old substring,new substring]." :
                    "Complete declaration function " + n + "(input) { ... } for " + n + ".js; one JSON value in and one out." }),
                required = names,
                additionalProperties = false
            });
        }

        private sealed class Tool(Attempt attempt, string id) : IAgentTool
        {
            public ToolDescriptor Descriptor { get; } = new(id, id, "1.0", id == Read ?
                "Read the editable files and public behavior examples." : attempt.ActiveRepair!=null ? "Submit complete JS initially. On rejection patch once using @@ and a JSON pair." :
                "Submit complete JS sources atomically. Correct rejected submissions once.",
                attempt.Schema(id));
            public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
            public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
            public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default) =>
                ValueTask.FromResult(attempt.Invoke(id, call.Arguments, ct));
        }
    }
}
