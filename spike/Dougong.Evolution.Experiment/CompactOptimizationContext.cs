using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static JsonElement CompactOptimizationContext(HarnessOptimizationRequest request, IReadOnlyList<HistoricalSearchEvidence>? history,
        out IReadOnlyDictionary<string, string> sourceMap)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var tasks = new Dictionary<string, string>(StringComparer.Ordinal);
        var observations = new Dictionary<string, HarnessDevelopmentObservation>(StringComparer.Ordinal);
        string Add(HarnessDevelopmentObservation observation)
        {
            var id = "E-" + Program.Hash(observation.EvidenceId)[..24];
            if (sources.TryGetValue(id, out var path) && path != observation.EvidenceId) throw new InvalidDataException("Evidence ID collision");
            sources[id] = observation.EvidenceId;
            if (tasks.TryGetValue(observation.TaskId, out var prompt) && prompt != observation.Prompt) throw new InvalidDataException("Task prompt drift in memory");
            tasks[observation.TaskId] = observation.Prompt;
            if (!observations.ContainsKey(id)) observations[id] = observation;
            return id;
        }
        var current = request.Observations.Select(Add).ToArray();
        var protectedSources = request.ProtectedObservations.Select(Add).ToArray();
        var previous = request.PreviousAttempts.Select(a => new { a.Round, a.Kept, a.Reason, Parameters = a.Bundle is null ? null : Parameters(a.Bundle), Evidence = a.Observations.Select(Add).ToArray() }).ToArray();
        var rich = observations.Keys.ToHashSet(StringComparer.Ordinal);
        var historical = (history ?? []).Select(h => new { h.RejectionReason, h.Parameters, OriginalEvidence = h.OriginalObservations.Select(Add).ToArray(), CandidateEvidence = h.CandidateObservations.Select(Add).ToArray() }).ToArray();
        foreach (var latest in observations.GroupBy(x => (x.Value.TaskId, x.Value.Passed)).Select(g => g.Last().Key)) rich.Add(latest);
        var facts = observations.ToDictionary(x => x.Key, x => (object)new { x.Value.TaskId, x.Value.Passed, x.Value.Metrics,
            Checks = x.Value.Checks.Select(c => new { c.Name, c.Passed }),
            CompilerCodes = Regex.Matches(x.Value.Feedback, @"CS\d{4}").Select(m => m.Value).Distinct().ToArray(),
            FallbackFeedback = x.Value.ExecutionEvidence is null ? x.Value.Feedback[..Math.Min(1000, x.Value.Feedback.Length)] : null,
            ExecutionEvidence = rich.Contains(x.Key) ? x.Value.ExecutionEvidence : null,
            ExecutionDetailsOmitted = x.Value.ExecutionEvidence is not null && !rich.Contains(x.Key) });
        sourceMap = sources;
        return JsonSerializer.SerializeToElement(new { Schema = "host-grounded-compact-context.v1", request.Objective, CurrentParameters = Parameters(request.CurrentBundle) ?? new ExecutionParameters(false, false, false, 8192, 180),
            BaseMethod = request.CurrentBundle.Assets.Single(a => a.Kind == HarnessAssetKind.SystemPrompt && a.Target == "method").Content,
            FeatureGuarantees = new {
                CompileEdits = "Actual .NET compile/reject before commit while shared build2 slots remain, then explicit syntax-only fallback; no extra model requests.",
                ContractEvidence = "Checks ONLY O-id coverage and existence of exact candidate quotes. Does NOT detect undefined names/types, CS errors, deadlocks, immutable behavior or true clause satisfaction; no extra executions.",
                DiagnosticContext = "Only local formatting of actual compiler/source facts; zero additional model/build/public calls. Not a semantic checker.",
                PreloadSource = "Exact existing readable source/dependencies, no validation; no extra HTTP call.",
                EarlyPublicFeedback = "One real public run after first committed edit; consumes existing public2 pool; not full contract/acceptance.",
                ContractReview = "Fallible independent model review, at most2 additional calls SHARED with repair inside12; may add substantial latency. No behavior guarantee." },
            RuntimeCaps = new { Seconds = 420, TotalModelRequests = 12, IndependentBuilds = 2, PublicRuns = 2, FinalSubmitRequest = 11 },
            CurrentOptimizationSources = current, CurrentPassedCheckProtections = protectedSources, PreviousAttempts = previous, HistoricalDevelopment = historical, Tasks = tasks, Evidence = facts,
            EvidenceSelection = "All current-campaign execution excerpts plus latest stored historical example per task/outcome. Older metrics/check facts retained; elided detail remains in saved artifacts.", ProvenanceRule = "Host owns source attribution to current optimization inputs. Proposal output contains parameters and hypothesis only; it cannot invent citation IDs. Historical successes/failures remain distinct facts. All scores and source artifacts are retained separately." }, CompactEvidenceJson);
    }
}
