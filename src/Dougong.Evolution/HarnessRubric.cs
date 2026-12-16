using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>Independent calibration data. Counterexamples and references never enter a model prompt.</summary>
public sealed record HarnessCalibration(string Reference, string[] Accept, string[] Reject);

/// <summary>A host-owned pure deterministic comparison. Version the ID when behavior changes.
/// No I/O, model calls, mutable state or activation authority.</summary>
public sealed record HarnessComparison(string Id, string Description, Func<string, string, bool> Matches);

/// <summary>A frozen, deterministic evaluator. Models select checks but cannot supply grades or executable code.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HarnessRubric(string Comparison, bool RequireJson, string[] RequiredFields)
{
    [JsonIgnore]
    internal HarnessComparison? Custom { get; init; }

    internal void Validate()
    {
        if ((Comparison is not ("exact" or "json" or "terms") && (Custom == null || Custom.Id != Comparison)) || RequiredFields is not { Length: <= 32 } ||
            RequiredFields.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 128) ||
            RequiredFields.Distinct().Count() != RequiredFields.Length ||
            (!RequireJson && (Comparison == "json" || RequiredFields.Length > 0)))
            throw new InvalidDataException("Invalid evaluation contract.");
    }

    private static JsonElement? Parse(string text)
    {
        try { using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false }); return doc.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    public IReadOnlyList<HarnessCheckResult> Grade(string reference, string output, string evidenceId)
    {
        Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceId);
        var checks = new List<HarnessCheckResult>();
        var expected = RequireJson ? Parse(reference) ?? throw new InvalidDataException("Invalid reference JSON.") : default;
        var actual = RequireJson ? Parse(output) : null;
        if (RequireJson)
        {
            checks.Add(new("json", actual?.ValueKind == expected.ValueKind, evidenceId));
            foreach (var field in RequiredFields)
            {
                if (expected.ValueKind != JsonValueKind.Object || !expected.TryGetProperty(field, out var value))
                    throw new InvalidDataException("Reference missing a required field.");
                checks.Add(new("field:" + field, actual is { ValueKind: JsonValueKind.Object } obj &&
                    obj.TryGetProperty(field, out var result) && JsonElement.DeepEquals(value, result), evidenceId));
            }
        }
        bool matches = Comparison switch
        {
            "exact" => output == reference,
            "json" => actual is { } json && JsonElement.DeepEquals(json, expected),
            "terms" => reference.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .All(term => output.Contains(term, StringComparison.Ordinal)),
            _ => Custom!.Matches(reference, output)
        };
        checks.Add(new("reference", matches, evidenceId));
        return checks.AsReadOnly();
    }

    public void Calibrate(HarnessCalibration test)
    {
        if (test.Accept is null || test.Reject is not { Length: > 0 }) throw new InvalidDataException("Missing counterexample.");
        bool Pass(string output) => Grade(test.Reference, output, "calibration").All(c => c.Passed);
        if (!Pass(test.Reference) || test.Accept.Any(a => !Pass(a)) || test.Reject.Any(Pass))
            throw new InvalidDataException("Generated checks disagree with independent examples.");
    }

    internal static async Task<(HarnessRubric Rubric, long Tokens)> Generate(string goal, IChatClient client,
        Func<UsageDetails, HarnessResourceUsage> meter, string directory, HarnessComparison[] comparisons, CancellationToken ct)
    {
        const string instructions = """
            Compile the business goal into one deterministic evaluation specification, no markdown.
            Return exactly {"comparison":"exact","requireJson":true,"requiredFields":[]}.
            Select comparison from exact (byte-for-byte text including JSON formatting), json (semantic JSON equality),
            terms (every reference line must appear verbatim). Set requireJson for JSON outputs.
            List only mandatory top-level JSON property names explicitly stated by the goal in requiredFields.
            Never invent data, answers or field names. If the goal cannot be evaluated using these checks return {}.
            """;
        var catalog = comparisons.Length == 0 ? "" : "\nAdditional allowed comparison IDs and descriptions: " +
            JsonSerializer.Serialize(comparisons.Select(c => new { c.Id, c.Description }), HarnessBundleRules.Json);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(420));
        var response = await client.GetResponseAsync([new(ChatRole.System, instructions + catalog), new(ChatRole.User, goal)],
            new ChatOptions { MaxOutputTokens = 8192 }, deadline.Token).WaitAsync(deadline.Token);
        var usage = response.Usage == null ? null : meter(response.Usage);
        await HarnessFiles.Publish(Path.Combine(directory, "generation-" + Guid.NewGuid().ToString("N") + ".json"),
            new { usage, response.FinishReason }, ct);
        if (usage?.Tokens is not (> 0 and < 3000000) || usage.Currency != "PLAN" || response.FinishReason == ChatFinishReason.Length)
            throw new InvalidDataException("Incomplete or unmetered rubric.");
        ChatHarnessBundleOptimizer.CheckResponse(response, 16384);
        var rubric = JsonSerializer.Deserialize<HarnessRubric>(ChatHarnessBundleOptimizer.JsonPayload(response.Text), HarnessBundleRules.Json)
            ?? throw new InvalidDataException("Missing rubric.");
        rubric = rubric with { Custom = comparisons.SingleOrDefault(c => c.Id == rubric.Comparison) };
        rubric.Validate();
        return (rubric, usage.Tokens.Value);
    }
}
