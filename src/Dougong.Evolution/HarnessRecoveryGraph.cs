using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Compare a composed prefix with its last module on a known-good upstream value.</summary>
public sealed record HarnessStageDiagnosis(string Module, bool PrefixPassed, bool IsolatedPassed);

/// <summary>Observed state transitions followed by value-dependent dispatch between modules.
/// No transition or branch is invented when public observations are incomplete.</summary>
public sealed class HarnessRecoveryGraph
{
    internal const string Prefix = "route-v1:";
    public string Identity { get; }
    public string Entry { get; }
    private readonly Dictionary<string, string> start;
    private readonly Dictionary<(string, string), string> transitions;
    private readonly Dictionary<string, HarnessBehavior> consumers;

    private HarnessRecoveryGraph(string entry, HarnessBehavior[] rows, Dictionary<string, string> initial,
        Dictionary<(string, string), string> actions, Dictionary<string, HarnessBehavior> routes)
    {
        Entry = entry;
        start = initial;
        transitions = actions;
        consumers = routes;
        Identity = Prefix + HarnessEditCatalog.Hash(JsonSerializer.Serialize(rows.Select(r => new { r.Module, r.Input, r.Expected })));
    }

    public static HarnessRecoveryGraph? Learn(IEnumerable<HarnessBehavior> examples)
    {
        var rows = examples.Take(17).ToArray();
        if (rows.Length is < 6 or > 16 || rows.Any(r => r == null || string.IsNullOrEmpty(r.Module) || r.Via != null || r.Input.ValueKind == JsonValueKind.Undefined ||
            r.Input.GetRawText().Length > 8192 || r.Expected.ValueKind != JsonValueKind.String || r.Expected.GetString()!.Length > 128)) return null;
        var sequences = rows.Where(r => r.Input.ValueKind == JsonValueKind.Array).ToArray();
        if (sequences.Length == 0 || sequences.Any(r => r.Module != sequences[0].Module || r.Input.GetArrayLength() is < 1 or > 16 ||
            r.Input.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || x.GetString()!.Length > 128))) return null;
        var entry = sequences[0].Module;
        var initial = new Dictionary<string, string>(StringComparer.Ordinal);
        var actions = new Dictionary<(string, string), string>();
        var routes = new Dictionary<string, HarnessBehavior>(StringComparer.Ordinal);
        foreach (var r in rows.Where(r => r.Module != entry))
            if (r.Input.ValueKind != JsonValueKind.String || !routes.TryAdd(r.Input.GetString()!, r with { Expected = r.Expected.Clone() })) return null;
        if (routes.Count + sequences.Length != rows.Length) return null;
        foreach (var r in sequences.Where(r => r.Input.GetArrayLength() == 1))
            if (!initial.TryAdd(r.Input[0].GetString()!, r.Expected.GetString()!)) return null;
        if (initial.Count is < 2 or > 5 || initial.Values.Distinct().Count() != initial.Count) return null;
        foreach (var r in sequences.Where(r => r.Input.GetArrayLength() == 2))
        {
            var signal = r.Input[1].GetString()!;
            if (!initial.TryGetValue(r.Input[0].GetString()!, out var previous) || !initial.ContainsKey(signal) ||
                !actions.TryAdd((previous, signal), r.Expected.GetString()!)) return null;
        }
        var graph = new HarnessRecoveryGraph(entry, rows, initial, actions, routes);
        var paths = sequences.Select(r => graph.Trace(r.Input)).ToArray();
        if (paths.Any(p => p.Count < 3) || paths.SelectMany(p => p).Select(p => p.Module).Distinct().Count() < 4 ||
            !paths.SelectMany(p => p.SkipLast(1)).Select(p => p.Expected.GetString()!).ToHashSet().SetEquals(routes.Keys) ||
            !sequences.Any(r => r.Input.GetArrayLength() >= 3) ||
            paths.Zip(sequences).Any(pair => !JsonElement.DeepEquals(pair.First[0].Expected, pair.Second.Expected))) return null;
        // Require an observed retry loop and an exit, plus at least two distinct routes.
        if (!actions.Any(a => a.Key.Item1 == a.Value && actions.Any(b => b.Key.Item1 == a.Value && b.Value != a.Value)) ||
            paths.Select(p => string.Join("/", p.Select(n => n.Module))).Distinct().Count() < 2) return null;
        return graph;
    }

    /// <summary>Return public prefix assertions in order. Unknown edges and cycles abstain.</summary>
    public IReadOnlyList<HarnessBehavior> Trace(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() is < 1 or > 64 ||
            input.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String) ||
            !start.TryGetValue(input[0].GetString()!, out var state)) return [];
        for (int i = 1; i < input.GetArrayLength(); i++)
            if (!transitions.TryGetValue((state, input[i].GetString()!), out state)) return [];
        var result = new List<HarnessBehavior> { new(Entry, input.Clone(), JsonSerializer.SerializeToElement(state)) { Relation = Identity } };
        while (consumers.TryGetValue(state, out var next))
        {
            if (result.Count == 8 || result.Any(p => p.Module == next.Module)) return [];
            result.Add(new(next.Module, input.Clone(), next.Expected.Clone()) { Via = result.Select(p => p.Module).ToArray(), Relation = Identity });
            state = next.Expected.GetString()!;
        }
        return result.AsReadOnly();
    }

    /// <summary>Using the same bounded JS evaluator, separate propagated errors from independent failures.</summary>
    public IReadOnlyList<HarnessStageDiagnosis> Diagnose(HarnessProject project, JsonElement input, CancellationToken ct = default)
    {
        _ = new HarnessProjectCatalog([project]);
        if (Learn(project.Examples)?.Identity != Identity) throw new InvalidDataException("Graph does not match project.");
        var path = Trace(input);
        return Compare(project.Files, path, ct);
    }

    internal static HarnessStageDiagnosis[] Compare(Dictionary<string, string> files, IReadOnlyList<HarnessBehavior> path,
        CancellationToken ct)
    {
        var stages = new List<HarnessStageDiagnosis>();
        for (int i = 0; i < path.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = path[i];
            var prefix = HarnessProjectCatalog.Pass(files, p, ct);
            var isolated = i == 0 ? prefix : HarnessProjectCatalog.Pass(files, p with { Via = null, Input = path[i - 1].Expected }, ct);
            stages.Add(new(p.Module, prefix, isolated));
        }
        return stages.ToArray();
    }

    /// <summary>Compile only closed transition tables. Drafts must still be explicitly submitted
    /// and are subject to the original host, private, receipt and budget checks.</summary>
    public IReadOnlyDictionary<string, string>? Draft(HarnessProject project, CancellationToken ct = default)
        => Compile(project, false, ct);

    /// <summary>Propose a patch for an incomplete transition table when each missing row is consistent
    /// with exactly one of two hypotheses: latch the prior state or replace it with the next signal.
    /// Inferred edges are never used as labels, and the proposal is never applied automatically.</summary>
    public IReadOnlyDictionary<string, string>? Propose(HarnessProject project, CancellationToken ct = default)
        => Compile(project, true, ct);

    private IReadOnlyDictionary<string, string>? Compile(HarnessProject project, bool infer, CancellationToken ct)
    {
        if (Learn(project.Examples)?.Identity != Identity || project.Files.Count is < 4 or > 8 ||
            project.Files.Keys.Any(n => !System.Text.RegularExpressions.Regex.IsMatch(n, @"\A[A-Za-z][A-Za-z0-9]{0,47}\.js\z")))
            return null;
        var signals = start.Keys.ToArray();
        var states = start.Values.ToArray();
        var matrix = new List<int[]>();
        foreach (var state in states)
        {
            var row = new List<int>();
            foreach (var signal in signals)
            {
                if (!transitions.TryGetValue((state, signal), out var next))
                {
                    if (!infer) return null;
                    var observed = transitions.Where(t => t.Key.Item1 == state).ToArray();
                    bool sticky = observed.All(t => t.Value == state);
                    bool latest = observed.All(t => t.Value == start[t.Key.Item2]);
                    if (sticky == latest) return null;
                    next = sticky ? state : start[signal];
                }
                if (Array.IndexOf(states, next) < 0) return null;
                row.Add(Array.IndexOf(states, next));
            }
            matrix.Add(row.ToArray());
        }
        static string Js(object x) => JsonSerializer.Serialize(x);
        var draft = new Dictionary<string, string>();
        foreach (var module in project.Files.Keys)
        {
            ct.ThrowIfCancellationRequested();
            var header = "function " + module[..^3] + "(x){";
            if (module == Entry)
                draft[module] = header + "var a=" + Js(signals) + ",s=" + Js(states) + ",t=" + Js(matrix) +
                    ",i=a.indexOf(x[0]);for(var k=1;k<x.length;k++){i=t[i][a.indexOf(x[k])];}return s[i];}";
            else
            {
                var pairs = consumers.Values.Where(e => e.Module == module).ToArray();
                if (pairs.Length == 0) return null;
                draft[module] = header + "return " + Js(pairs.Select(e => e.Expected)) + "[" +
                    Js(pairs.Select(e => e.Input)) + ".indexOf(x)];}";
            }
            if (draft[module].Length > 8192) return null;
        }
        return project.Examples.Concat(Probes(project.Examples)).All(p => HarnessProjectCatalog.Pass(draft, p, ct))
            ? draft : null;
    }

    private HarnessBehavior[] Probes(HarnessBehavior[] rows)
    {
        var output = new List<HarnessBehavior>();
        foreach (var loop in transitions.Where(a => a.Key.Item1 == a.Value))
        {
            var exits = transitions.Where(a => a.Key.Item1 == loop.Value).ToArray();
            if (exits.Length < 2) continue;
            var first = start.SingleOrDefault(p => p.Value == loop.Value).Key;
            if (first == null) continue;
            foreach (var repeats in new[] { 2, 4 })
                foreach (var edge in exits)
                {
                    var x = JsonSerializer.SerializeToElement(new[] { first }.Concat(Enumerable.Repeat(loop.Key.Item2, repeats)).Append(edge.Key.Item2));
                    if (rows.Any(r => JsonElement.DeepEquals(r.Input, x))) continue;
                    var path = Trace(x);
                    if (path.Count < 3 || output.Count + path.Count > 48) return [];
                    output.AddRange(path);
                }
        }
        return output.Select(x => x.Module).Distinct().Count() >= 4 ? output.ToArray() : [];
    }

    internal static HarnessBehavior[] Rebuild(HarnessBehavior[] rows, HarnessBehavior seed)
    {
        var graph = Learn(rows);
        if (graph == null || seed.Relation != graph.Identity || seed != rows.First(x => x.Module == graph.Entry))
            throw new InvalidDataException("Recovery graph changed.");
        return graph.Probes(rows);
    }

    public static HarnessInferencePlan Infer(IEnumerable<HarnessProject> projects, CancellationToken ct = default)
    {
        var plan = HarnessDataFlow.Infer(projects, ct);
        var decisions = plan.Decisions.ToList();
        foreach (var task in plan.Projects)
        {
            ct.ThrowIfCancellationRequested();
            if (task.Examples.Any(x => x.Relation != null) || Learn(task.Examples) is not { } graph) continue;
            var probes = graph.Probes(task.Examples);
            if (probes.Length == 0 || probes.Any(p => task.Tests.Any(t => t.Module == p.Module &&
                (t.Via ?? []).SequenceEqual(p.Via ?? []) && JsonElement.DeepEquals(t.Input, p.Input)))) continue;
            int i = Array.FindIndex(task.Examples, t => t.Module == graph.Entry);
            task.Examples[i] = task.Examples[i] with { Relation = graph.Identity };
            decisions.Add(new(task.Id, graph.Entry, graph.Identity, i,
                Array.FindLastIndex(task.Examples, t => t.Module == graph.Entry && t.Input.GetArrayLength() >= 3), null,
                probes.Count(p => !HarnessProjectCatalog.Pass(task.Files, p, ct)), probes.Length));
        }
        _ = new HarnessProjectCatalog(plan.Projects);
        return new(plan.Projects, decisions.ToArray());
    }
}
