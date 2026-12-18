using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Public seed and host-graded foreground evidence. Never include reserved cases or private labels.</summary>
public sealed record HarnessRelationHistory(string Project, string Requirement, HarnessBehavior Seed,
    Dictionary<string, string> Submission, Dictionary<string, string> Before, HarnessTaskEvaluation Evaluation);

public sealed record HarnessRelationDecision(string Project, string Module, string Relation,
    int Seed, int? Witness, string? EvidenceId, int InitialFailures, int Generated);

public sealed record HarnessInferencePlan(HarnessProject[] Projects, HarnessRelationDecision[] Decisions);

/// <summary>Conservative metamorphic inference over public observations. No access to private expected values.</summary>
public static class HarnessRelationInference
{
    private static string Hash(string value) => HarnessEditCatalog.Hash(value);

    private static bool Supports(string goal, string relation)
    {
        var text = goal.ToLowerInvariant();
        bool Has(params string[] terms) => terms.Any(term => text.Contains(term, StringComparison.Ordinal));
        if (Has("not ", "except ", "unless ", "不允许", "例外")) return false;
        return relation switch
        {
            "rename-symbol" => Has("code point", "codepoint", "码点") &&
                !Has("normalize", "case insensitive", "uppercase", "lowercase", "grapheme", "code unit", "字素"),
            "permutation" => Has("minimum", "maximum", "median", "sum of", "average", "最小值", "最大值", "中位数", "总和") &&
                !Has("prefix", "running", "first", "last", "ordered", "顺序", "首个"),
            "idempotent" => Has("deduplicate", "distinct", "unique", "去重") &&
                !Has("frequency", "count occurrences", "exactly once", "频次"),
            _ => false
        };
    }

    internal static bool HasFailure(HarnessRelationHistory h, CancellationToken ct) =>
        h.Seed.Input.ValueKind == JsonValueKind.String ? Reproduces(h, "rename-symbol", ct) :
        Reproduces(h, "permutation", ct) || Reproduces(h, "idempotent", ct);

    // Validate the execution and reconstruct the exact submission receipt before replay.
    private static bool Reproduces(HarnessRelationHistory history, string relation, CancellationToken ct)
    {
        var score = history.Evaluation;
        if (!score.Completed || score.Passed || !Guid.TryParseExact(score.EvidenceId, "N", out _) ||
            score.Checks.Any(c => c.EvidenceId != score.EvidenceId) ||
            !score.Checks.Any(c => c.Name == "source" && c.Passed) ||
            !score.Checks.Any(c => c.Name is "boundary" or "behavior" && !c.Passed) ||
            score.ExecutionEvidence is not { ValueKind: JsonValueKind.Object } evidence ||
            !evidence.TryGetProperty("trace", out var raw) ||
            !evidence.TryGetProperty("projectTask", out var flag) || flag.ValueKind != JsonValueKind.True ||
            !Supports(history.Requirement, relation)) return false;
        HarnessRunTrace? trace;
        try { trace = raw.Deserialize<HarnessRunTrace>(HarnessBundleRules.Json); }
        catch (JsonException) { return false; }
        if (trace is not { Outcome: AgentRunOutcome.Completed, Requests: >= 2 and <= 12, Calls.Count: >= 2 } ||
            trace.Calls.Any(c => c is not { Outcome: ToolCallOutcome.Succeeded }) ||
            trace.Calls[0].ToolId != "inspect_project" || trace.Calls[^1].ToolId != "submit_project") return false;
        var seed = history.Seed with { Relation = relation };
        var submitted = history.Submission;
        if (submitted.Count is < 2 or > 8 || !submitted.ContainsKey(seed.Module) || seed.Via != null ||
            submitted.Any(f => !System.Text.RegularExpressions.Regex.IsMatch(f.Key, @"\A[a-zA-Z][a-zA-Z0-9]{0,47}\.js\z") ||
                f.Value.Length > 16384)) return false;
        if (submitted.Keys.Any(k => !history.Before.ContainsKey(k))) return false;
        var receipt = JsonSerializer.Serialize(new
        {
            project = history.Project,
            changes = submitted.Select(f => new
            { file = f.Key, before = history.Before[f.Key], after = Hash(f.Value), source = f.Value })
        });
        if (Hash(receipt) != trace.Calls[^1].ContentHash) return false;
        IReadOnlyList<HarnessBehavior> probes;
        try { probes = HarnessBoundaryChecks.Generate([seed]); }
        catch (InvalidDataException) { return false; }
        return HarnessProjectCatalog.Pass(submitted, seed, ct) && probes.Any(t => !HarnessProjectCatalog.Pass(submitted, t, ct));
    }

    private static bool Same(JsonElement a, JsonElement b) => JsonElement.DeepEquals(a, b);

    // Find an independent public witness. Conflicting observations veto the entire relation.
    private static int Witness(HarnessBehavior[] rows, int index, string relation)
    {
        var a = rows[index];
        int witness = -1;
        for (int j = 0; j < rows.Length; j++)
        {
            var b = rows[j];
            if (j == index || b.Module != a.Module || b.Via != null || b.Input.ValueKind != a.Input.ValueKind) continue;
            if (relation == "rename-symbol")
            {
                string x = a.Input.GetString()!, y = b.Input.GetString()!;
                if (x.Length != y.Length || !x.Any(char.IsAsciiLetter)) continue;
                char from = x.Where(char.IsAsciiLetter).Min(), to = y[x.IndexOf(from)];
                if (!char.IsAsciiLetter(to) || x.Contains(to) || x.Replace(from, to) != y) continue;
                var mapped = JsonSerializer.Serialize(a.Expected);
                if (a.Expected.ValueKind is not (JsonValueKind.String or JsonValueKind.Array or JsonValueKind.Number) ||
                    mapped.Contains('\\') || mapped.Contains('{') || mapped.Contains(to)) return -1;
                if (!Same(JsonSerializer.Deserialize<JsonElement>(mapped.Replace(from, to)), b.Expected)) return -2;
            }
            else
            {
                var x = a.Input.EnumerateArray().ToArray();
                var y = b.Input.EnumerateArray().ToArray();
                if (x.Concat(y).Any(v => !v.TryGetSafeInteger())) continue;
                var left = x.Select(v => v.GetInt32()).ToArray();
                var right = y.Select(v => v.GetInt32()).ToArray();
                if (relation == "permutation" ? !left.Order().SequenceEqual(right.Order()) :
                    !left.Distinct().SequenceEqual(right.Distinct())) continue;
                if (!Same(a.Expected, b.Expected)) return -2;
            }
            witness = j;
        }
        return witness;
    }

    private static bool TryGetSafeInteger(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _);

    public static HarnessInferencePlan Infer(IEnumerable<HarnessProject> projects,
        IReadOnlyList<HarnessRelationHistory> development, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var tasks = JsonSerializer.Deserialize<HarnessProject[]>(JsonSerializer.SerializeToUtf8Bytes(projects.Take(129)))!;
        _ = new HarnessProjectCatalog(tasks);
        if (development.Count > 32) throw new InvalidDataException("Too many historical records.");
        var decisions = new List<HarnessRelationDecision>();
        var evidence = new Dictionary<string, string>();
        foreach (var h in development)
        {
            ct.ThrowIfCancellationRequested();
            if (tasks.Any(t => t.Id == h.Project || t.Requirement.Trim() == h.Requirement.Trim() ||
                t.Files.Values.Any(code => h.Before.ContainsValue(Hash(code)))))
                throw new InvalidDataException("Development and evaluation overlap.");
            foreach (var kind in h.Seed.Input.ValueKind == JsonValueKind.String ?
                new[] { "rename-symbol" } : new[] { "permutation", "idempotent" })
                if (Reproduces(h, kind, ct)) evidence.TryAdd(kind, h.Evaluation.EvidenceId);
        }
        for (int k = 0; k < tasks.Length; k++)
        {
            var task = tasks[k];
            var rows = task.Examples.ToArray();
            foreach (var module in rows.Select(r => r.Module).Distinct())
            {
                if (rows.Any(r => r.Module == module && r.Relation != null)) continue;
                var options = new List<HarnessRelationDecision>();
                foreach (var kind in new[] { "rename-symbol", "permutation", "idempotent" })
                {
                    if (!Supports(task.Requirement, kind)) continue;
                    evidence.TryGetValue(kind, out var prior);
                    if (prior == null && kind == "rename-symbol") continue;
                    var shape = kind == "rename-symbol" ? JsonValueKind.String : JsonValueKind.Array;
                    var seeds = Enumerable.Range(0, rows.Length)
                        .Where(i => rows[i].Module == module && rows[i].Via == null && rows[i].Input.ValueKind == shape)
                        .Select(i => (Index: i, Match: Witness(rows, i, kind))).ToArray();
                    if (seeds.Any(pair => pair.Match == -2)) continue;
                    foreach (var (i, j) in seeds)
                    {
                        ct.ThrowIfCancellationRequested();
                        var seed = rows[i];
                        // A single public text example can be corroborated by two BMP controls.
                        // Require a verified historical failure and a live supplementary-plane mismatch.
                        if (j < 0 && (kind != "rename-symbol" || seeds.Length != 1 || prior == null)) continue;
                        IReadOnlyList<HarnessBehavior> probes;
                        try { probes = HarnessBoundaryChecks.Generate([seed with { Relation = kind }]); }
                        catch (InvalidDataException) { continue; }
                        if (probes.Any(p => rows.Concat(task.Tests).Any(t => t.Module == module && t.Via == null && Same(t.Input, p.Input)))) continue;
                        if (!HarnessProjectCatalog.Pass(task.Files, seed, ct)) continue;
                        if (j >= 0 && !HarnessProjectCatalog.Pass(task.Files, rows[j], ct)) continue;
                        if (j < 0)
                        {
                            IReadOnlyList<HarnessBehavior> controls;
                            try { controls = HarnessBoundaryChecks.Generate([seed with { Relation = kind }], ["Ω", "森"]); }
                            catch (InvalidDataException) { continue; }
                            if (controls.Count != 2 || controls.Any(c => task.Tests.Any(t => t.Module == module &&
                                t.Via == null && Same(t.Input, c.Input)) || !HarnessProjectCatalog.Pass(task.Files, c, ct))) continue;
                        }
                        int failures = probes.Count(t => !HarnessProjectCatalog.Pass(task.Files, t, ct));
                        if (j < 0 && failures != probes.Count) continue;
                        options.Add(new(task.Id, module, kind, i, j < 0 ? null : j, prior, failures, probes.Count));
                        break;
                    }
                }
                if (options.Count != 1) continue;
                var chosen = options[0];
                rows[chosen.Seed] = rows[chosen.Seed] with { Relation = chosen.Relation };
                decisions.Add(chosen);
            }
            tasks[k] = task with { Examples = rows };
        }
        _ = new HarnessProjectCatalog(tasks);
        return new(tasks, decisions.ToArray());
    }
}
