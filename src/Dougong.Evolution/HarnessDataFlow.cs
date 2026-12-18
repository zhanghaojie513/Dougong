using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Compose an inferred producer with a consumer supported by public observations and explicit task semantics.</summary>
public static class HarnessDataFlow
{
    internal const string Prefix = "flow-v1:";
    private static string? Contract(HarnessProject task, HarnessBehavior seed)
    {
        if (seed.Via is not [var producer]) return null;
        // Prefer a complete public truth table. Never select a predicate from one negative.
        var direct = task.Examples.Where(e => e.Module == seed.Module && e.Via == null).ToArray();
        var inputs = task.Examples.Where(e => e.Module == producer && e.Via == null).ToArray();
        if (direct.Length >= 3 && direct.All(e => e.Input.ValueKind == JsonValueKind.String &&
            e.Expected.ValueKind is JsonValueKind.True or JsonValueKind.False) &&
            direct.Count(e => e.Expected.GetBoolean()) == 1 &&
            HarnessStructuredVerifier.Learn(inputs) is { Kind: "state" } state &&
            state.Program.EnumerateObject().Select(x => x.Name).ToHashSet().SetEquals(direct.Select(e => e.Input.GetString()!)) &&
            inputs.All(e => direct.Any(d => JsonElement.DeepEquals(d.Input, e.Expected))))
            return "equal=" + direct.Single(e => e.Expected.GetBoolean()).Input.GetString();
        if (direct.Length >= 3 && direct.All(e => e.Input.ValueKind == JsonValueKind.Object && e.Expected.ValueKind == JsonValueKind.Array)
            && direct.Any(e => e.Input.EnumerateObject().Select(x => x.Name).SequenceEqual(
                e.Input.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal)) == false))
            return "keys";
        if (direct.Length >= 3 && direct.All(e => e.Input.ValueKind == JsonValueKind.String &&
            e.Expected.ValueKind == JsonValueKind.Number && e.Expected.TryGetInt32(out var count) &&
            count == e.Input.GetString()!.EnumerateRunes().Count()) &&
            direct.Any(e => e.Input.GetString()!.Length != e.Expected.GetInt32()) &&
            direct.Any(e => e.Input.GetString()!.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)))
            return "observed-runes";
        var name = Regex.Escape(seed.Module[..^3]);
        var clause = Regex.Match(task.Requirement, $@"\b{name} takes the first result directly and returns ([^.]+)\.",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!clause.Success) return null;
        var text = clause.Groups[1].Value;
        if (text == "the number of Unicode code points of the resulting string" &&
            task.Requirement.Contains("All unlisted characters stay unchanged.", StringComparison.Ordinal)) return "runes";
        var equal = Regex.Match(text, @"^true exactly when the state equals ([a-zA-Z0-9_-]{1,64})$");
        if (equal.Success) return "equal=" + equal.Groups[1].Value;
        return text == "the sorted list of own keys, ascending lexicographically" ? "keys" : null;
    }

    internal static void Validate(HarnessProject task)
    {
        foreach (var seed in task.Examples.Where(e => e.Relation?.StartsWith(Prefix, StringComparison.Ordinal) == true))
            if (Contract(task, seed) is not { } op || Prefix + op != seed.Relation)
                throw new InvalidDataException("Flow contract changed.");
    }

    internal static HarnessBehavior[] Generate(HarnessBehavior[] rows, HarnessBehavior seed)
    {
        if (seed.Via is not [var producer]) return [];
        var upstream = rows.Where(x => x.Module == producer && x.Via == null).ToArray();
        if (HarnessStructuredVerifier.Learn(upstream) is not { } program) return [];
        var op = seed.Relation![Prefix.Length..];
        JsonElement? Render(JsonElement x)
        {
            if (op is "runes" or "observed-runes" && program.Kind == "text" && x.ValueKind == JsonValueKind.String)
                return JsonSerializer.SerializeToElement(x.GetString()!.EnumerateRunes().Count());
            if (op.StartsWith("equal=", StringComparison.Ordinal) && program.Kind == "state" && x.ValueKind == JsonValueKind.String)
                return JsonSerializer.SerializeToElement(x.GetString() == op[6..]);
            if (op == "keys" && program.Kind == "object" && x.ValueKind == JsonValueKind.Object)
                return JsonSerializer.SerializeToElement(x.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            return null;
        }
        var direct = rows.Where(x => x.Module == seed.Module && x.Via == null).ToArray();
        var joined = rows.Where(x => x.Module == seed.Module && x.Via is [var name] && name == producer).ToArray();
        if (direct.Length == 0 || joined.Length == 0 ||
            direct.Any(d => Render(d.Input) is not { } y || !JsonElement.DeepEquals(y, d.Expected)) ||
            joined.Any(j => program.Evaluate(j.Input) is not { } mid || Render(mid) is not { } y ||
                !JsonElement.DeepEquals(y, j.Expected)) ||
            !joined.Any(j => program.Evaluate(j.Input) is { } mid && direct.Any(d => JsonElement.DeepEquals(mid, d.Input)))) return [];
        var candidates = program.Generate(upstream).Concat(upstream).ToList();
        if (op == "runes")
        {
            foreach (var symbol in new[] { "🛰", "𠮷", "𝄞" })
            {
                if (program.Program.TryGetProperty(symbol, out _)) continue;
                var atom = upstream[0];
                candidates.Insert(0, atom with { Input = JsonSerializer.SerializeToElement(symbol + atom.Input.GetString() + symbol),
                    Expected = JsonSerializer.SerializeToElement(symbol + atom.Expected.GetString() + symbol) });
            }
        }
        var probes = candidates.Where(c => !joined.Any(j => JsonElement.DeepEquals(j.Input, c.Input)))
            .Select(c => seed with { Input = c.Input, Expected = Render(c.Expected)!.Value }).ToArray();
        if (program.Kind == "state")
        {
            if (!probes.Any(p => p.Expected.GetBoolean()) || probes.All(p => p.Expected.GetBoolean())) return [];
            probes = probes.OrderByDescending(p => p.Expected.GetBoolean()).Take(3)
                .Concat(probes.Where(p => !p.Expected.GetBoolean()).Take(3)).Distinct().ToArray();
        }
        return probes.Take(6).ToArray();
    }

    // Missing wiring can be reconstructed only when multiple distinct consumer inputs
    // identify a unique producer. A synthetic join is a consequence of two public facts.
    private static HarnessProject Join(HarnessProject task)
    {
        var examples = task.Examples;
        var modules = examples.Where(e => e.Via == null).GroupBy(e => e.Module).ToArray();
        foreach (var consumer in modules)
        {
            if (examples.Length >= 16 || examples.Any(e => e.Module == consumer.Key && e.Via != null)) continue;
            var producers = modules.Where(g => g.Key != consumer.Key && consumer.Count(c =>
                g.Any(p => JsonElement.DeepEquals(p.Expected, c.Input))) >= 3).Take(2).ToArray();
            if (producers.Length != 1) continue;
            var source = producers[0];
            var first = source.First(p => consumer.Any(c => JsonElement.DeepEquals(p.Expected, c.Input)));
            var matched = consumer.First(c => JsonElement.DeepEquals(first.Expected, c.Input));
            var join = matched with { Via = [source.Key], Input = first.Input, Relation = null };
            if (task.Tests.Any(t => t.Module == join.Module && t.Via is [var via] && via == source.Key &&
                JsonElement.DeepEquals(t.Input, join.Input))) continue;
            var proposed = task with { Examples = [..examples, join] };
            if (Contract(proposed, join) is not { } op) continue;
            var checks = Generate(proposed.Examples, join with { Relation = Prefix + op });
            if (checks.Length >= 2 && !checks.Any(c => task.Tests.Any(t => t.Module == c.Module &&
                (t.Via ?? []).SequenceEqual(c.Via!) && JsonElement.DeepEquals(t.Input, c.Input))))
                examples = proposed.Examples;
        }
        return task with { Examples = examples };
    }

    public static HarnessInferencePlan Infer(IEnumerable<HarnessProject> projects, CancellationToken ct = default)
    {
        var plan = HarnessVerifierSynthesis.Infer(projects, ct);
        var decisions = plan.Decisions.ToList();
        var tasks = plan.Projects.Select(Join).ToArray();
        foreach (var task in tasks)
        {
            foreach (var row in task.Examples.Where(e => e.Via is [_]).GroupBy(e => e.Module).Select(g => g.First()).ToArray())
            {
                ct.ThrowIfCancellationRequested();
                if (row.Relation != null || Contract(task, row) is not { } op) continue;
                int index = Array.IndexOf(task.Examples, row);
                var seed = row with { Relation = Prefix + op };
                var probes = Generate(task.Examples, seed);
                if (probes.Length < 2 || probes.Any(p => task.Tests.Any(t => t.Module == p.Module &&
                    (t.Via ?? []).SequenceEqual(p.Via!) && JsonElement.DeepEquals(t.Input, p.Input)))) continue;
                task.Examples[index] = seed;
                decisions.Add(new(task.Id, row.Module, seed.Relation!, index,
                    Array.FindIndex(task.Examples, r => r.Module == row.Module && r.Via == null), null,
                    probes.Count(p => !HarnessProjectCatalog.Pass(task.Files, p, ct)), probes.Length));
            }
        }
        _ = new HarnessProjectCatalog(tasks);
        return new(tasks, decisions.ToArray());
    }
}
