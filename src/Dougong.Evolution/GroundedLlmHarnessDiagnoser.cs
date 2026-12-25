using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution;

/// <summary>Execution bounds and policy guardrails for grounded LLM root-cause diagnosis.</summary>
public sealed record GroundedDiagnoserOptions
{
    public long MaxTokensPerDiagnosis { get; init; } = 8_192;
    public int MaxEvidenceChars { get; init; } = 24_000;
    public int MaxOutputTokens { get; init; } = 1024;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(45);
    public bool AllowSdkRouteWithoutBuildFault { get; init; } = false;
}

/// <summary>
/// Two-stage evidence diagnoser: deterministic fast-path via <see cref="EvidenceHarnessDiagnoser"/> first,
/// followed by a bounded, citation-verified LLM semantic root-cause pass for complete turns that did not fail
/// with an explicit tool/build fault (e.g., missed constraints, wrong tool choice, or subtle instruction drift).
/// Any ungrounded or fabricated sequence citation downgrades safely to <see cref="HarnessRoute.Investigate"/>.
/// </summary>
public sealed class GroundedLlmHarnessDiagnoser : IHarnessDiagnoser
{
    private readonly IChatClient _client;
    private readonly GroundedDiagnoserOptions _options;
    private readonly IHarnessDiagnoser _fastPath;

    public GroundedLlmHarnessDiagnoser(
        IChatClient client,
        GroundedDiagnoserOptions? options = null,
        IHarnessDiagnoser? fastPath = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _options = options ?? new GroundedDiagnoserOptions();
        ValidateOptions(_options);
        _fastPath = fastPath ?? new EvidenceHarnessDiagnoser();
    }

    public async Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        cancellationToken.ThrowIfCancellationRequested();

        var fast = await _fastPath.DiagnoseAsync(evidence, cancellationToken).ConfigureAwait(false);
        if (fast.Route != HarnessRoute.Investigate || !evidence.Complete || evidence.RequiresReconciliation)
            return fast;

        var validSequences = evidence.Records.Select(r => r.Sequence).ToHashSet();
        if (validSequences.Count == 0)
            return fast;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_options.Timeout);

        var packet = BuildRedactedEvidencePacket(evidence, _options.MaxEvidenceChars);
        var messages = new[]
        {
            new ChatMessage(ChatRole.System, BuildSystemPrompt(_options.AllowSdkRouteWithoutBuildFault)),
            new ChatMessage(ChatRole.User, packet)
        };
        var chatOptions = new ChatOptions { MaxOutputTokens = _options.MaxOutputTokens };

        ChatResponse response;
        try
        {
            response = await _client.GetResponseAsync(messages, chatOptions, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            return Downgrade(fast, "Grounded LLM diagnosis timed out; downgraded to Investigate.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Downgrade(fast, $"Grounded LLM diagnosis failed ({ex.GetType().Name}); downgraded to Investigate.");
        }

        if (response.Usage is { } usage)
        {
            var total = usage.TotalTokenCount ?? ((usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0));
            if (total > _options.MaxTokensPerDiagnosis)
                return Downgrade(fast, $"Grounded LLM diagnosis exceeded token budget ({total} > {_options.MaxTokensPerDiagnosis}); downgraded to Investigate.");
        }

        return ParseAndVerify(response.Text ?? "", validSequences, fast, _options.AllowSdkRouteWithoutBuildFault);
    }

    private static HarnessDiagnosis ParseAndVerify(
        string rawText,
        HashSet<long> validSequences,
        HarnessDiagnosis fallback,
        bool allowSdkWithoutBuildFault)
    {
        var jsonText = StripCodeFence(rawText.Trim());
        if (string.IsNullOrWhiteSpace(jsonText))
            return Downgrade(fallback, "Grounded LLM diagnosis returned empty output; downgraded to Investigate.");

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Downgrade(fallback, "Grounded LLM diagnosis must return a JSON object; downgraded to Investigate.");

            if (!root.TryGetProperty("route", out var routeEl) || routeEl.ValueKind != JsonValueKind.String)
                return Downgrade(fallback, "Grounded LLM diagnosis returned an invalid or disallowed route; downgraded to Investigate.");
            var routeText = routeEl.GetString()!.Trim();
            if (routeText.Length == 0 || !char.IsAsciiLetter(routeText[0])
                || !Enum.TryParse<HarnessRoute>(routeText, ignoreCase: true, out var route)
                || !Enum.IsDefined(route)
                || route == HarnessRoute.Reconcile)
                return Downgrade(fallback, "Grounded LLM diagnosis returned an invalid or disallowed route; downgraded to Investigate.");

            if (route == HarnessRoute.Sdk && !allowSdkWithoutBuildFault)
                return Downgrade(fallback, "SDK route without committed build/source fault is disabled by policy; downgraded to Investigate.");

            if (!root.TryGetProperty("reason", out var reasonEl) || reasonEl.ValueKind != JsonValueKind.String)
                return Downgrade(fallback, "Grounded LLM diagnosis omitted reason; downgraded to Investigate.");
            var reason = HarnessEvidenceRedaction.Redact(reasonEl.GetString()!.Trim());
            if (string.IsNullOrWhiteSpace(reason))
                return Downgrade(fallback, "Grounded LLM diagnosis returned blank reason; downgraded to Investigate.");
            if (reason.Length > 1000) reason = reason[..1000];

            if (!root.TryGetProperty("evidenceSequences", out var seqEl) || seqEl.ValueKind != JsonValueKind.Array)
                return Downgrade(fallback, "Grounded LLM diagnosis omitted evidenceSequences; downgraded to Investigate.");

            var cited = new List<long>();
            var seen = new HashSet<long>();
            foreach (var item in seqEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var seq))
                    return Downgrade(fallback, "Grounded LLM diagnosis included non-integer sequence citation; downgraded to Investigate.");
                if (!validSequences.Contains(seq))
                    return Downgrade(fallback, $"Grounded LLM diagnosis cited nonexistent record sequence {seq}; downgraded to Investigate.");
                if (seen.Add(seq)) cited.Add(seq);
            }

            if (cited.Count == 0)
                return Downgrade(fallback, "Grounded LLM diagnosis cited zero evidence sequences; downgraded to Investigate.");

            if (root.TryGetProperty("failureHypothesis", out var hypEl) && hypEl.ValueKind == JsonValueKind.String)
            {
                var hyp = HarnessEvidenceRedaction.Redact(hypEl.GetString()!.Trim());
                if (!string.IsNullOrWhiteSpace(hyp))
                {
                    if (hyp.Length > 400) hyp = hyp[..400];
                    reason = $"{reason} [hypothesis: {hyp}]";
                }
            }

            return new HarnessDiagnosis(route, reason, Array.AsReadOnly(cited.ToArray()));
        }
        catch (JsonException)
        {
            return Downgrade(fallback, "Grounded LLM diagnosis returned malformed JSON; downgraded to Investigate.");
        }
    }

    private static HarnessDiagnosis Downgrade(HarnessDiagnosis fallback, string reason) =>
        new(HarnessRoute.Investigate, reason, fallback.EvidenceSequences);

    private static string BuildSystemPrompt(bool allowSdkWithoutBuildFault)
    {
        var allowedRoutes = allowSdkWithoutBuildFault
            ? "Application, Sdk, Preference, Environment, Investigate"
            : "Application, Preference, Environment, Investigate";
        return $$"""
            You are a grounded root-cause diagnoser for an Agent Harness.
            Inspect the committed turn evidence and user negative feedback, then return ONLY a single JSON object:
            {"route":"<Route>","reason":"<concise root cause>","evidenceSequences":[<integer record sequences>],"failureHypothesis":"<specific actionable hypothesis>"}
            Rules:
            - route MUST be one of: {{allowedRoutes}}.
            - Choose Application when prompts, tool selection/usage, completion checks, context handling, or workflow rules caused the user-visible failure.
            - Choose Preference for pure UX/presentation preference without agent capability defect.
            - Choose Environment for external service/network/quota/latency issues.
            - Choose Investigate if the committed evidence is insufficient to justify an optimization hypothesis.
            - Every number in evidenceSequences MUST match an exact "sequence" field from the provided records. Never invent sequence numbers.
            - Output raw JSON only, with no prose outside the JSON object.
            """;
    }

    private static string BuildRedactedEvidencePacket(HarnessEvidence evidence, int maxChars)
    {
        var sb = new StringBuilder();
        var header = JsonSerializer.Serialize(new
        {
            feedback = new
            {
                evidence.Feedback.RecordSequence,
                rating = evidence.Feedback.Rating.ToString(),
                category = evidence.Feedback.Category?.ToString(),
                note = evidence.Feedback.Note is null ? null : HarnessEvidenceRedaction.Redact(evidence.Feedback.Note)
            },
            recordCount = evidence.Records.Count
        }, HarnessBundleRules.Json);
        sb.AppendLine(header);
        sb.AppendLine("records:");

        var budget = Math.Max(1024, maxChars - sb.Length);
        var perRecordMax = Math.Clamp(budget / Math.Max(1, Math.Min(evidence.Records.Count, 24)), 200, 2000);
        foreach (var record in evidence.Records)
        {
            var payload = HarnessEvidenceRedaction.Redact(record.Payload.GetRawText());
            if (payload.Length > perRecordMax)
                payload = payload[..perRecordMax] + "...[truncated]";
            var line = JsonSerializer.Serialize(new
            {
                sequence = record.Sequence,
                kind = record.Kind.ToString(),
                payload
            }, HarnessBundleRules.Json);
            if (sb.Length + line.Length + 2 > maxChars)
                break;
            sb.AppendLine(line);
        }
        return sb.ToString();
    }

    private static string StripCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        var firstNewline = text.IndexOf('\n');
        if (firstNewline < 0) return text;
        var body = text[(firstNewline + 1)..];
        var lastFence = body.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? body[..lastFence].Trim() : body.Trim();
    }

    private static void ValidateOptions(GroundedDiagnoserOptions options)
    {
        if (options.MaxTokensPerDiagnosis <= 0 || options.MaxEvidenceChars < 1024 || options.MaxOutputTokens < 128
            || options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentException("Invalid grounded diagnoser options.", nameof(options));
    }
}
