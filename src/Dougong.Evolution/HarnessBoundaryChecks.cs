using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dougong.Evolution;

/// <summary>Host-authorized metamorphic relations. Never infer labels from model output.</summary>
public static class HarnessBoundaryChecks
{
    /// <summary>Only public examples may supply a transformation. No private test or proposed source is consulted.</summary>
    public static IReadOnlyList<HarnessBehavior> Generate(IEnumerable<HarnessBehavior> examples) =>
        Generate(examples, ["𝄞", "𠀀", "🧭"]);

    internal static IReadOnlyList<HarnessBehavior> Generate(IEnumerable<HarnessBehavior> examples, string[] replacements)
    {
        var result = new List<HarnessBehavior>();
        var rows = examples.ToArray();
        foreach (var example in rows)
        {
            if (example.Relation == null) continue;
            void Add(JsonElement input, JsonElement expected)
            {
                if (JsonElement.DeepEquals(input, example.Input)) return;
                foreach (var other in result)
                {
                    if (other.Module != example.Module || !(other.Via ?? []).SequenceEqual(example.Via ?? []) ||
                        !JsonElement.DeepEquals(input, other.Input)) continue;
                    if (!JsonElement.DeepEquals(expected, other.Expected))
                        throw new InvalidDataException("Conflicting boundary expectations.");
                    return;
                }
                if (result.Count >= 48 || input.GetRawText().Length > 16384 || expected.GetRawText().Length > 16384)
                    throw new InvalidDataException("Boundary probe budget exceeded.");
                result.Add(example with { Input = input, Expected = expected, Via = example.Via?.ToArray() });
            }
            var start = result.Count;
            switch (example.Relation)
            {
                case string route when route.StartsWith(HarnessRecoveryGraph.Prefix, StringComparison.Ordinal):
                    var pathChecks = HarnessRecoveryGraph.Rebuild(rows, example);
                    if (result.Count + pathChecks.Length > 48) throw new InvalidDataException("Graph exceeds probe budget.");
                    result.AddRange(pathChecks);
                    break;
                case string flow when flow.StartsWith(HarnessDataFlow.Prefix, StringComparison.Ordinal):
                    foreach (var probe in HarnessDataFlow.Generate(rows, example)) Add(probe.Input, probe.Expected);
                    break;
                case string rule when rule.StartsWith(HarnessStructuredVerifier.Prefix, StringComparison.Ordinal):
                    foreach (var probe in HarnessStructuredVerifier.Rebuild(rows, example)) Add(probe.Input, probe.Expected);
                    break;
                case string name when name.StartsWith(HarnessVerifierSynthesis.Prefix, StringComparison.Ordinal):
                    foreach (var probe in HarnessVerifierSynthesis.Rebuild(rows, example))
                        Add(probe.Input, probe.Expected);
                    break;
                case "rename-symbol":
                    // Rename one data symbol bijectively, including occurrences in nested string values.
                    // The host promises this operation preserves semantics. Never change object keys.
                    var symbols = new HashSet<char>();
                    void Scan(JsonElement value)
                    {
                        if (value.ValueKind == JsonValueKind.String)
                            foreach (var ch in value.GetString()!) { if (char.IsAsciiLetter(ch)) symbols.Add(ch); }
                        if (value.ValueKind == JsonValueKind.Array)
                            foreach (var child in value.EnumerateArray()) Scan(child);
                        if (value.ValueKind == JsonValueKind.Object)
                            foreach (var child in value.EnumerateObject()) Scan(child.Value);
                    }
                    Scan(example.Input);
                    if (symbols.Count == 0) throw new InvalidDataException("No data symbol to rename.");
                    string original = symbols.Min().ToString();
                    foreach (var symbol in replacements)
                    {
                        bool collision = false;
                        JsonNode? Map(JsonElement value)
                        {
                            switch (value.ValueKind)
                            {
                                case JsonValueKind.String:
                                    var text = value.GetString()!;
                                    if (text.Contains(symbol, StringComparison.Ordinal)) collision = true;
                                    return JsonValue.Create(text.Replace(original, symbol, StringComparison.Ordinal));
                                case JsonValueKind.Array:
                                    return new JsonArray(value.EnumerateArray().Select(Map).ToArray());
                                case JsonValueKind.Object:
                                    var obj = new JsonObject();
                                    foreach (var field in value.EnumerateObject()) obj.Add(field.Name, Map(field.Value));
                                    return obj;
                                default: return JsonNode.Parse(value.GetRawText());
                            }
                        }
                        var input = JsonSerializer.SerializeToElement(Map(example.Input));
                        var expected = JsonSerializer.SerializeToElement(Map(example.Expected));
                        if (!collision) Add(input, expected);
                    }
                    break;
                case "permutation":
                case "idempotent":
                    if (example.Input.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Expected an array.");
                    var items = example.Input.EnumerateArray().ToArray();
                    if (example.Relation == "permutation")
                    {
                        Add(JsonSerializer.SerializeToElement(items.Reverse()), example.Expected);
                        if (items.Length > 2) Add(JsonSerializer.SerializeToElement(items.Skip(1).Concat(items.Take(1))), example.Expected);
                    }
                    else
                    {
                        Add(JsonSerializer.SerializeToElement(items.Concat(items)), example.Expected);
                        Add(JsonSerializer.SerializeToElement(items.SelectMany(x => new[] { x, x })), example.Expected);
                    }
                    break;
                default: throw new InvalidDataException("Unsupported public relation.");
            }
            if (result.Count == start) throw new InvalidDataException("No distinct probes for declared relation.");
        }
        return result.AsReadOnly();
    }
}
