using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Bounded synthesis of an integer recurrence from public prefix observations.
/// The verifier is a postfix expression, never source code supplied by a model.</summary>
public static class HarnessVerifierSynthesis
{
    internal const string Prefix = "append-v1:";
    private const long Limit = 9007199254740991;
    private sealed record Row(int Index, int[] Items, long Value);
    private sealed record Transition(Row From, int Item, long Target);
    private sealed record Proposal(string Code, int Seed, int Witness, HarnessBehavior[] Checks);

    private static long Apply(string op, long a, long b)
    {
        checked
        {
            var result = op switch
            {
                "+" => a + b,
                "-" => a - b,
                "*" => a * b,
                "min" => Math.Min(a, b),
                "max" => Math.Max(a, b),
                "sq" => a * a,
                "abs" => Math.Abs(a),
                "positive" => a > 0 ? 1L : 0L,
                _ => throw new InvalidDataException("Invalid verifier instruction.")
            };
            return result is >= -Limit and <= Limit ? result : throw new OverflowException();
        }
    }

    /// <summary>Execute a bounded, synthesized expression for one appended integer.</summary>
    public static long Evaluate(string code, long previous, int item, int length, int last)
    {
        if (code.Length > 80 || previous is < -Limit or > Limit || length is < 1 or > 64)
            throw new InvalidDataException("Invalid verifier input.");
        Span<long> stack = stackalloc long[6];
        int top = 0;
        var ops = code.Split(' ');
        if (ops.Length > 6) throw new InvalidDataException("Verifier exceeds instruction limit.");
        foreach (var op in ops)
        {
            if (op is "p" or "x" or "n" or "index" or "last" or "1")
                stack[top++] = op switch { "p" => previous, "x" => item, "n" => length, "index" => length + 1, "last" => last, _ => 1 };
            else
            {
                bool unary = op is "sq" or "abs" or "positive";
                if (top < (unary ? 1 : 2)) throw new InvalidDataException("Verifier stack underflow.");
                long right = unary ? 0 : stack[--top];
                stack[top - 1] = Apply(op, stack[top - 1], right);
            }
        }
        return top == 1 ? stack[0] : throw new InvalidDataException("Invalid verifier stack.");
    }

    private sealed record Expr(string Code, long[] Values);
    private static List<string> Search(Transition[] fit, CancellationToken ct)
    {
        var levels = Enumerable.Range(0, 7).Select(_ => new List<Expr>()).ToArray();
        foreach (var op in new[] { "p", "x", "n", "index", "last", "1" })
            levels[1].Add(new(op, fit.Select(t => Run(op, t.From, t.Item)).ToArray()));
        int attempts = 0;
        for (int size = 2; size <= 6; size++)
        {
            var found = new List<string>();
            void Try(string op, Expr a, Expr? b)
            {
                if ((++attempts & 255) == 0) ct.ThrowIfCancellationRequested();
                if (attempts > 250000) throw new InvalidDataException("Synthesis budget exceeded.");
                var values = new long[fit.Length];
                bool match = true;
                try
                {
                    for (int i = 0; i < fit.Length; i++)
                    {
                        values[i] = Apply(op, a.Values[i], b?.Values[i] ?? 0);
                        match &= values[i] == fit[i].Target;
                    }
                }
                catch (OverflowException) { return; }
                var code = b == null ? $"{a.Code} {op}" : $"{a.Code} {b.Code} {op}";
                if (size < 6) levels[size].Add(new(code, values));
                if (match) found.Add(code);
            }
            foreach (var a in levels[size - 1])
                foreach (var op in new[] { "abs", "positive", "sq" }) Try(op, a, null);
            for (int i = 1; i < size - 1; i++)
                foreach (var a in levels[i])
                    foreach (var b in levels[size - 1 - i])
                        foreach (var op in new[] { "+", "-", "*", "min", "max" })
                            if (op == "-" || string.CompareOrdinal(a.Code, b.Code) <= 0) Try(op, a, b);
            if (found.Count > 0) return found;
        }
        return [];
    }

    private static long Run(string code, Row row, int item) => Evaluate(code, row.Value, item, row.Items.Length, row.Items[^1]);

    private static Proposal? Discover(HarnessBehavior[] examples, string module, CancellationToken ct)
    {
        var rows = new List<Row>();
        for (int i = 0; i < examples.Length; i++)
        {
            var e = examples[i];
            if (e.Module != module || e.Via != null) continue;
            if (e.Input.ValueKind != JsonValueKind.Array || e.Input.GetArrayLength() is < 1 or > 63 ||
                e.Expected.ValueKind != JsonValueKind.Number || !e.Expected.TryGetInt64(out var value) || value is < -Limit or > Limit ||
                e.Input.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out _))) return null;
            rows.Add(new(i, e.Input.EnumerateArray().Select(x => x.GetInt32()).ToArray(), value));
        }
        var edges = (from a in rows
                     from b in rows
                     where b.Items.Length == a.Items.Length + 1 &&
            b.Items.AsSpan(0, a.Items.Length).SequenceEqual(a.Items)
                     select new Transition(a, b.Items[^1], b.Value)).ToArray();
        if (edges.Length < 8 || edges.Select(t => t.From.Items[0]).Distinct().Count() < 2) return null;
        // Reserve the last third of observations before expression enumeration.
        int split = edges.Length * 2 / 3;
        var fit = edges[..split];
        if (fit.Select(e => e.Item).Distinct().Count() < 4 || fit.Select(e => e.From.Value).Distinct().Count() < 3) return null;
        var control = edges[split..];
        if (!control.Any(t => t.Item < 0) || !control.Any(t => t.Item > 0) ||
            !control.Any(t => t.From.Value != t.Target)) return null;
        var programs = Search(fit, ct);
        if (programs.Count is 0 or > 128) return null;
        var code = programs[0];
        if (!code.Split(' ').Contains("p") || !code.Split(' ').Contains("x")) return null;
        try
        {
            // Extremum rules need signed extremes in the controls. Otherwise signed
            // maximum and maximum magnitude can agree on every training observation.
            if ((code.Contains("max") || code.Contains("min")) &&
                (!control.Any(t => t.Item < 0 && -(long)t.Item > t.From.Items.Max(v => Math.Abs((long)v))) ||
                 !control.Any(t => t.Item > 0 && t.Item > t.From.Items.Max(v => Math.Abs((long)v))))) return null;
            foreach (var expression in programs)
                if (edges[split..].Any(e => Run(expression, e.From, e.Item) != e.Target)) return null;
            var checks = new List<HarnessBehavior>();
            var items = fit.Select(t => t.Item).Distinct().Order().ToArray();
            var order = new[] { items[0], items[^1], items[items.Length / 2] }.Concat(items).Distinct().ToArray();
            foreach (var row in rows.OrderByDescending(r => r.Items.Length))
                foreach (var x in order)
                {
                    int[] arg = [.. row.Items, x];
                    if (rows.Any(r => r.Items.SequenceEqual(arg))) continue;
                    long y = Run(code, row, x);
                    if (programs.Any(c => Run(c, row, x) != y)) return null;
                    if (checks.Count < 6 && checks.Count(t => t.Input.GetArrayLength() == arg.Length && t.Input[0].GetInt32() == arg[0]) < 3)
                        checks.Add(new(module, JsonSerializer.SerializeToElement(arg), JsonSerializer.SerializeToElement(y))
                        { Relation = Prefix + code });
                }
            if (checks.Count != 6 || checks.Select(t => t.Expected.GetInt64()).Distinct().Count() < 2) return null;
            return new(code, rows[0].Index, edges[split].From.Index, checks.ToArray());
        }
        catch (OverflowException) { return null; }
    }

    internal static IReadOnlyList<HarnessBehavior> Rebuild(HarnessBehavior[] rows, HarnessBehavior seed)
    {
        var proposal = Discover(rows, seed.Module, default);
        if (proposal == null || Prefix + proposal.Code != seed.Relation || rows[proposal.Seed] != seed)
            throw new InvalidDataException("Verifier does not reproduce from public examples.");
        return proposal.Checks;
    }

    public static HarnessInferencePlan Infer(IEnumerable<HarnessProject> projects, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var tasks = JsonSerializer.Deserialize<HarnessProject[]>(JsonSerializer.SerializeToUtf8Bytes(projects.Take(129)))!;
        _ = new HarnessProjectCatalog(tasks);
        var decisions = new List<HarnessRelationDecision>();
        foreach (var task in tasks)
        {
            foreach (var group in task.Examples.GroupBy(t => t.Module))
            {
                ct.ThrowIfCancellationRequested();
                if (group.Any(t => t.Relation != null)) continue;
                var observations = group.Where(t => t.Via == null).ToArray();
                if (HarnessStructuredVerifier.Learn(observations) is { } structured)
                {
                    var probes = structured.Generate(observations);
                    if (probes.Length == 0 || probes.Any(c => task.Tests.Any(t => t.Module == c.Module && t.Via == null &&
                        JsonElement.DeepEquals(t.Input, c.Input)))) continue;
                    int seed = Array.IndexOf(task.Examples, observations[0]);
                    task.Examples[seed] = observations[0] with { Relation = structured.Identity };
                    decisions.Add(new(task.Id, group.Key, structured.Identity, seed, Array.IndexOf(task.Examples, observations[^1]),
                        null, probes.Count(c => !HarnessProjectCatalog.Pass(task.Files, c, ct)), probes.Length));
                    continue;
                }
                if (observations.Length < 9) continue;
                var proposal = Discover(task.Examples, group.Key, ct);
                if (proposal == null || proposal.Checks.Any(c => task.Tests.Any(t => t.Module == group.Key && t.Via == null &&
                    JsonElement.DeepEquals(t.Input, c.Input)))) continue;
                var relation = Prefix + proposal.Code;
                task.Examples[proposal.Seed] = task.Examples[proposal.Seed] with { Relation = relation };
                int failed = proposal.Checks.Count(c => !HarnessProjectCatalog.Pass(task.Files, c, ct));
                decisions.Add(new(task.Id, group.Key, relation, proposal.Seed, proposal.Witness, null, failed, proposal.Checks.Length));
            }
        }
        _ = new HarnessProjectCatalog(tasks);
        return new(tasks, decisions.ToArray());
    }
}
