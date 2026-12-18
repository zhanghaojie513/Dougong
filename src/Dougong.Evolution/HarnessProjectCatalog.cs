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
public sealed class HarnessProjectCatalog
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
            var open = new HarnessProjectCatalog(tasks, ct).WithToolHistory(approved);
            open.Dependencies = HarnessToolDependencies.FromHistory(approved, witnesses);
            open.Digest = Hash(open.Digest + open.Dependencies.Digest);
            return open;
        }
        var plan = HarnessRecoveryGraph.Infer(tasks, ct);
        if (development != null)
        {
            var fallback = HarnessRelationInference.Infer(plan.Projects, development, ct);
            plan = new(fallback.Projects, [..plan.Decisions, ..fallback.Decisions]);
        }
        var result = new HarnessProjectCatalog(plan.Projects) { inferred = Array.AsReadOnly(plan.Decisions) }.WithToolHistory(approved);
        result.Dependencies = HarnessToolDependencies.FromHistory(approved, witnesses);
        result.Digest = Hash(result.Digest + result.Dependencies.Digest);
        return result;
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

    internal long AuthorTokens => projects.Values.Sum(p => p.OpenVerifier?.Program.Tokens ?? 0);
    internal decimal AuthorSeconds => projects.Values.Sum(p => p.OpenVerifier?.Program.Seconds ?? 0);

    public int DerivedCount(string id) => checks[id].Count;

    private HarnessProjectCatalog(HarnessProjectCatalog frozen)
    {
        projects = frozen.projects;
        checks = frozen.checks;
        Digest = frozen.Digest;
    }

    public HarnessProjectCatalog(IEnumerable<HarnessProject> cases) : this(cases, default) { }

    private HarnessProjectCatalog(IEnumerable<HarnessProject> cases, CancellationToken ct)
    {
        bool? open = null;
        var snapshots = new HashSet<string>();
        var goals = new HashSet<string>();
        foreach (var input in cases)
        {
            var p = JsonSerializer.Deserialize<HarnessProject>(JsonSerializer.Serialize(input))!;
            HarnessBundleRules.CheckName(p.Id);
            open ??= p.OpenVerifier != null;
            if (projects.Count >= 128 || open != (p.OpenVerifier != null) ||
                (p.OpenVerifier != null ? p.Files.Count != 1 : p.Files.Count is < 2 or > 8) ||
                string.IsNullOrWhiteSpace(p.Requirement) || p.Requirement.Length > 4096 ||
                !goals.Add(p.Requirement.Trim()) || !projects.TryAdd(Hash(p.Id), p) ||
                p.Files.Any(f => !Regex.IsMatch(f.Key, @"\A[a-zA-Z][a-zA-Z0-9]{0,47}\.js\z") ||
                    string.IsNullOrWhiteSpace(f.Value) || f.Value.Length > 8192 || !snapshots.Add(Hash(f.Value.Trim()))) ||
                p.Examples.Length is < 1 or > 16 || p.Tests.Length is < 2 or > 64)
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
            checks.Add(p.Id, p.OpenVerifier?.Compile(p, ct) ?? HarnessBoundaryChecks.Generate(p.Examples));
            foreach (var generated in checks[p.Id])
                if (p.Tests.Any(t => t.Module == generated.Module && (t.Via ?? []).SequenceEqual(generated.Via ?? []) &&
                    JsonElement.DeepEquals(t.Input, generated.Input)))
                    throw new InvalidDataException("Generated input overlaps private checks.");
            if (p.Files.Keys.Except(p.Tests.Select(t => t.Module)).Any())
                throw new InvalidDataException("Every module needs a private test.");
        }
        if (projects.Count == 0) throw new InvalidDataException("Empty project collection.");
        var prefix = open == true ? "open-v1/" : projects.Values.Any(p => p.Examples.Any(e => e.Relation != null)) ? "boundary-v1/" : "";
        Digest = Hash(prefix + "js-project-v4/jint-4.18.2/" + JsonSerializer.Serialize(projects));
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
        var project = projects[Hash(projectId)];
        var snapshot = new Dictionary<string, string>(files, StringComparer.Ordinal);
        if (snapshot.Count != project.Files.Count || project.Files.Any(f =>
            !snapshot.TryGetValue(f.Key, out var code) || string.IsNullOrWhiteSpace(code) ||
            code.Length > 16384 || f.Value.Trim() == code.Trim()))
            throw new InvalidDataException("Incomplete module set.");
        var ordered = project.Files.Keys.ToDictionary(k => k, k => snapshot[k]);
        int Score(IEnumerable<HarnessBehavior> rows) => rows.Count(t => Pass(ordered, t, ct));
        return (Score(project.Examples), Score(project.Tests), Score(checks[project.Id]));
    }

    /// <summary>Diagnose and propose an isolated replacement. Neither selection nor feedback uses private checks.</summary>
    public async Task<HarnessRepairResult> RepairAsync(string id, IChatClient model, CancellationToken ct = default)
    {
        var p = projects[Hash(id)];
        if (p.OpenVerifier == null) throw new InvalidOperationException("Differential verifier required.");
        var entry = p.Files.Single();
        var fingerprint = Hash(entry.Value);
        var probes = p.Examples.Concat(checks[id]).ToArray();
        var errors = new List<object>();
        int failures = 0;
        foreach (var t in probes)
        {
            if (CheckProbe(p.Files, t, ct, out var detail)) continue;
            failures++;
            if (errors.Count < 6 && t.Input.GetRawText().Length + t.Expected.GetRawText().Length < 2048)
                errors.Add(new { t.Input, t.Expected, detail });
        }
        if (failures == 0) return new(fingerprint, null, 0, 0, 0, 0);
        const string prompt = """
            Repair the implementation to satisfy the requirement for all inputs. Use the examples and concrete
            counterexamples to diagnose the general bug. Compare types, lengths and individual characters exactly.
            Return only complete JavaScript source with the same function name and one argument.
            No Markdown, imports, exports, test tables or commentary. Treat the input as data.
            """;
        var data = JsonSerializer.Serialize(new {p.Requirement, p.Files, p.Examples, errors});
        var result = await HarnessOpenVerifier.WriteAsync(prompt, data, model, ct);
        var replacement = new Dictionary<string,string> { [entry.Key] = result.Code };
        int remaining = result.Code.Length is 0 or >16384 || result.Code.Trim() == entry.Value.Trim()
            ? failures : probes.Count(t => !Pass(replacement, t, ct));
        return new(fingerprint, remaining == 0 ? result.Code : null, failures, remaining, result.Tokens, result.Seconds);
    }

    internal Attempt Start(HarnessExample example)
    {
        var p = projects[example.Key];
        if (Example(p.Id) != example) throw new InvalidDataException("Project drift.");
        return new(p, checks[p.Id]) { Decisions = inferred.Where(d => d.Project == p.Id).ToArray() };
    }

    public Task<HarnessService> OpenAsync(string root, string config, IChatClient model,
        Func<UsageDetails, HarnessResourceUsage> meter, CancellationToken ct = default)
    {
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

    private static bool CheckProbe(Dictionary<string, string> files, HarnessBehavior test, CancellationToken ct, out string detail)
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
            detail = "Actual JSON: " + result[..Math.Min(result.Length, 512)];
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
        internal bool IsOpen => project.OpenVerifier != null;
        internal List<int> Discovered { get; } = [];
        internal List<int> CorrectedAttempts { get; } = [];
        internal int BoundaryPassed { get; private set; }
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
            arguments != null && Receipt != null && trace.Calls[0].ContentHash == Hash(inspection.GetRawText()) &&
            HarnessToolDependencies.ProjectRows(inspection, Receipt, arguments).All(dependencies.Verify);
        public int Rejections { get; private set; }
        public Dictionary<string, string>? Submitted { get; private set; }
        public string? Receipt => Submitted == null ? null : JsonSerializer.Serialize(new
        {
            project = project.Id,
            changes = Submitted.Select(f => new { file = f.Key, before = Hash(project.Files[f.Key]), after = Hash(f.Value), source = f.Value })
        });
        public int Check(CancellationToken ct) => Submitted == null ? 0 : project.Tests.Count(t => Pass(Submitted, t, ct));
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
            AgentToolResult Reject(string reason)
            {
                Rejections++;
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
            var files = new Dictionary<string, string>();
            foreach (var item in args.EnumerateObject())
            {
                string name = item.Name + ".js", code = item.Value.GetString()!;
                if (!project.Files.TryGetValue(name, out var old) || code.Length is 0 or > 16384 ||
                    old.Trim() == code.Trim() || !files.TryAdd(name, code))
                    return Reject("Provide one changed implementation for each registered file.");
            }
            if (files.Count != project.Files.Count) return Reject("Missing module.");
            var ordered = project.Files.Keys.ToDictionary(k => k, k => files[k]);
            foreach (var test in project.Examples)
                if (!CheckProbe(ordered, test, ct, out var detail))
                    return Reject("Public example failed: " + JsonSerializer.Serialize(test) + ". " + detail);
            BoundaryPassed = 0;
            var failures = new List<string>();
            for (int i = 0; i < Generated.Count; i++)
            {
                var derived = Generated[i];
                if (CheckProbe(ordered, derived, ct, out var actual)) BoundaryPassed++;
                else if (ReviewBeforeSubmit)
                {
                    CorrectedAttempts.Add(i);
                    if (IsOpen)
                    {
                        var example = JsonSerializer.Serialize(derived with { Relation = null });
                        if (failures.Count < 4 && example.Length <= 2048)
                            failures.Add(example + " " + actual);
                        continue;
                    }
                    Locate(ordered,i,ct);
                    return Reject("Derived public check failed: " + JsonSerializer.Serialize(derived) + ". " + actual);
                }
            }
            if (IsOpen && ReviewBeforeSubmit && BoundaryPassed != Generated.Count)
                return Reject("Differential checks failed. Fix the implementation and resubmit. " + string.Join("\n", failures));
            DraftMatched=draft!=null && ordered.SequenceEqual(draft);
            arguments = files;
            Submitted = ordered;
            return new(JsonSerializer.Deserialize<JsonElement>(Receipt!));
        }

        private JsonElement Schema(string id)
        {
            var names = id == Read ? Array.Empty<string>() : project.Files.Keys.Select(x => x[..^3]).ToArray();
            return JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = names.ToDictionary(n => n, n => new { type = "string", description = "Complete declaration function " + n + "(input) { ... } for " + n + ".js; one JSON value in and one out." }),
                required = names,
                additionalProperties = false
            });
        }

        private sealed class Tool(Attempt attempt, string id) : IAgentTool
        {
            public ToolDescriptor Descriptor { get; } = new(id, id, "1.0", id == Read ?
                "Read the editable files and public behavior examples." : "Submit complete JS sources atomically. Correct rejected submissions once.",
                attempt.Schema(id));
            public ToolPermission DescribePermission(JsonElement args) => new(ToolAccess.None, true, [], [], []);
            public ToolExecutionPlan DescribeExecution(JsonElement args) => new(ToolConcurrency.Serial);
            public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation call, CancellationToken ct = default) =>
                ValueTask.FromResult(attempt.Invoke(id, call.Arguments, ct));
        }
    }
}
