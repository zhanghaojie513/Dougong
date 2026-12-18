using System.Text;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Program learned exclusively from public observations. Unknown inputs abstain.</summary>
public sealed class HarnessStructuredVerifier
{
    internal const string Prefix = "structured-v1:";
    public string Kind { get; }
    public JsonElement Program { get; }
    public string Identity => Prefix + Kind + ":" + HarnessEditCatalog.Hash(Program.GetRawText());
    private readonly Func<JsonElement, JsonElement?> run;
    private readonly List<JsonElement> challenges;
    private HarnessStructuredVerifier(string kind, object program, Func<JsonElement, JsonElement?> evaluate, List<JsonElement> inputs)
    {
        Kind = kind;
        Program = J(program);
        run = evaluate;
        challenges = inputs;
    }
    private static JsonElement J(object? value) => JsonSerializer.SerializeToElement(value);
    public JsonElement? Evaluate(JsonElement input)
    {
        if (input.ValueKind == JsonValueKind.Undefined || input.GetRawText().Length > 8192) return null;
        var output = run(input);
        return output?.GetRawText().Length <= 16384 ? output : null;
    }

    private static HarnessStructuredVerifier? Text(HarnessBehavior[] rows)
    {
        if (rows.Any(r => r.Input.ValueKind != JsonValueKind.String || r.Expected.ValueKind != JsonValueKind.String)) return null;
        var atoms = rows.Where(r => r.Input.GetString()!.EnumerateRunes().Count() == 1).ToArray();
        if (atoms.Length < 2 || atoms.Length > 12 || rows.Count(r => r.Input.GetString()!.EnumerateRunes().Count() > 1) < 2 ||
            atoms.Any(a => a.Expected.GetString()!.Length > 64)) return null;
        var map = atoms.ToDictionary(r => r.Input.GetString()!, r => r.Expected.GetString()!);
        if (map.All(k => k.Key == k.Value)) return null;
        JsonElement? Transform(JsonElement x)
        {
            if (x.ValueKind != JsonValueKind.String) return null;
            var result = new StringBuilder();
            foreach (var ch in x.GetString()!.EnumerateRunes())
            {
                if (!map.TryGetValue(ch.ToString(), out var s) || result.Length + s.Length > 8192) return null;
                result.Append(s);
            }
            return J(result.ToString());
        }
        var alphabet = string.Concat(map.Keys);
        return new("text", map, Transform, map.Keys.Select(k => J(k + k + alphabet + k)).Append(J(alphabet + alphabet))
            .Append(J(string.Concat(map.Keys.Reverse()) + alphabet)).ToList());
    }

    private static bool ReadPath(JsonElement input, out string state, out string[] events)
    {
        state = ""; events = [];
        if (input.ValueKind != JsonValueKind.Object || input.EnumerateObject().Count() != 2 ||
            !input.TryGetProperty("state", out var start) || start.ValueKind != JsonValueKind.String ||
            !input.TryGetProperty("events", out var path) || path.ValueKind != JsonValueKind.Array ||
            path.GetArrayLength() > 64 || path.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)) return false;
        state = start.GetString()!;
        events = path.EnumerateArray().Select(x => x.GetString()!).ToArray();
        return true;
    }

    private static HarnessStructuredVerifier? Machine(HarnessBehavior[] rows)
    {
        var table = new Dictionary<string, Dictionary<string, string>>();
        int controls = 0;
        foreach (var row in rows)
        {
            if (!ReadPath(row.Input, out var state, out var events) || row.Expected.ValueKind != JsonValueKind.String) return null;
            if (events.Length != 1) { if (events.Length > 1) controls++; continue; }
            if (!table.ContainsKey(state)) table[state] = new();
            if (!table[state].TryAdd(events[0], row.Expected.GetString()!)) return null;
        }
        if (controls < 2 || table.Count < 2) return null;
        JsonElement? Replay(JsonElement input)
        {
            if (!ReadPath(input, out var s, out var events) || !table.ContainsKey(s)) return null;
            foreach (string e in events)
            {
                if (!table.TryGetValue(s, out var next) || !next.TryGetValue(e, out var dest)) return null;
                s = dest;
            }
            return J(s);
        }
        var tests = new List<JsonElement>();
        foreach (var (state, edges) in table)
            foreach (var (e, dest) in edges)
                if (table.TryGetValue(dest, out var step))
                    foreach (var (second, end) in step)
                        if (table.TryGetValue(end, out var last))
                            foreach (var third in last.Keys)
                                tests.Add(J(new { state, events = new[] { e, second, third } }));
        return new("state", table, Replay, tests);
    }

    private static IEnumerable<HarnessStructuredVerifier> Objects(HarnessBehavior[] rows)
    {
        if (rows.Any(r => r.Input.ValueKind != JsonValueKind.Array || r.Input.GetArrayLength() is < 1 or > 32 ||
            r.Input.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object) ||
            r.Expected.ValueKind != JsonValueKind.Object)) yield break;
        var seed = rows[0].Input[0];
        if (seed.EnumerateObject().Count() > 8 || rows.Count(r => r.Input.GetArrayLength() >= 2) < 2) yield break;
        foreach (var key in seed.EnumerateObject().Where(k => k.Value.ValueKind == JsonValueKind.String))
            foreach (var value in seed.EnumerateObject().Where(v => v.Name != key.Name))
                foreach (var op in new[] { "collect", "max", "min", "last", "first" })
                {
                    JsonElement? Reduce(JsonElement input)
                    {
                        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() > 64) return null;
                        var groups = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
                        foreach (var item in input.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key.Name, out var k) ||
                                k.ValueKind != JsonValueKind.String || !item.TryGetProperty(value.Name, out var v) ||
                                op is "max" or "min" && (v.ValueKind != JsonValueKind.Number || !v.TryGetDecimal(out _))) return null;
                            var name = k.GetString()!;
                            if (!groups.ContainsKey(name)) groups[name] = [];
                            groups[name].Add(v);
                        }
                        return J(groups.ToDictionary(k => k.Key, g => op switch
                        {
                            "collect" => J(g.Value),
                            "max" => g.Value.MaxBy(v => v.GetDecimal()),
                            "min" => g.Value.MinBy(v => v.GetDecimal()),
                            "last" => g.Value[^1],
                            _ => g.Value[0]
                        }));
                    }
                    var probes = new List<JsonElement>();
                    foreach (var name in new[] { "toString", "constructor", "valueOf", "hasOwnProperty", "keys", "北京" })
                    {
                        var copy = seed.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
                        copy[key.Name] = J(name);
                        probes.Add(J(new[] { J(copy), seed, J(copy) }));
                    }
                    yield return new("object", new { key = key.Name, value = value.Name, op }, Reduce, probes);
                }
    }

    public static HarnessStructuredVerifier? Learn(IEnumerable<HarnessBehavior> observations)
    {
        var rows = observations.Take(17).ToArray();
        if (rows.Length is < 3 or > 16 || rows.Any(r => r.Module != rows[0].Module || r.Via != null ||
            r.Input.GetRawText().Length > 8192 || r.Expected.GetRawText().Length > 8192) ||
            rows.Select(r => JsonSerializer.Serialize(r.Input)).Distinct().Count() != rows.Length) return null;
        IEnumerable<HarnessStructuredVerifier?> options = rows[0].Input.ValueKind switch
        {
            JsonValueKind.Array => Objects(rows),
            JsonValueKind.String => new[] { Text(rows) }.OfType<HarnessStructuredVerifier>(),
            JsonValueKind.Object => new[] { Machine(rows) }.OfType<HarnessStructuredVerifier>(),
            _ => Array.Empty<HarnessStructuredVerifier>()
        };
        var fits = options.OfType<HarnessStructuredVerifier>().Where(program => rows.All(r =>
            program.Evaluate(r.Input) is { } y && JsonElement.DeepEquals(y, r.Expected))).Take(2).ToArray();
        return fits.Length == 1 ? fits[0] : null;
    }

    internal HarnessBehavior[] Generate(HarnessBehavior[] rows)
    {
        var result = new List<HarnessBehavior>();
        foreach (var input in challenges)
        {
            if (rows.Concat(result).Any(r => JsonElement.DeepEquals(r.Input, input)) ||
                input.GetRawText().Length > 8192 || Evaluate(input) is not { } expected) continue;
            result.Add(new(rows[0].Module, input, expected) { Relation = Identity });
            if (result.Count == 6) break;
        }
        return result.Count >= 3 ? result.ToArray() : [];
    }

    internal static HarnessBehavior[] Rebuild(HarnessBehavior[] examples, HarnessBehavior seed)
    {
        var rows = examples.Where(t => t.Module == seed.Module && t.Via == null).ToArray();
        var compiled = Learn(rows);
        if (compiled == null || seed != rows[0] || seed.Relation != compiled.Identity)
            throw new InvalidDataException("Structured verifier failed reproduction.");
        return compiled.Generate(rows);
    }
}
