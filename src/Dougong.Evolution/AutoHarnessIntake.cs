using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>
/// Joins feedback to committed execution evidence, diagnoses and routes application/SDK improvements,
/// and persists inert review proposals. No feedback or generated text can itself activate a version or patch code.
/// </summary>
public sealed class AutoHarnessIntake
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _root;
    private readonly IHarnessDiagnoser _diagnoser;
    private readonly IHarnessChangePlanner? _application;
    private readonly IHarnessChangePlanner? _sdk;

    public AutoHarnessIntake(string root, IHarnessDiagnoser diagnoser,
        IHarnessChangePlanner? applicationPlanner = null, IHarnessChangePlanner? sdkPlanner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root); ArgumentNullException.ThrowIfNull(diagnoser);
        _root = Path.GetFullPath(root); Directory.CreateDirectory(_root);
        _diagnoser = diagnoser; _application = applicationPlanner; _sdk = sdkPlanner;
    }

    public async Task<HarnessIntakeResult> ProcessAsync(IAgentStore session, IMessageFeedbackStore feedback,
        AutoHarnessPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(feedback); Validate(policy);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(policy.Timeout);
        var ct = deadline.Token;
        var listed = await feedback.ListAsync(ct).WaitAsync(ct);
        if (listed.Truncated) return new(false, "Feedback log is truncated; restore it before generating changes.", []);
        var negatives = listed.Items.Where(f => f.Rating == FeedbackRating.Negative).OrderBy(f => f.RecordSequence).ToArray();
        if (negatives.Length == 0) return new(true, "No negative feedback; no optimizer invoked.", []);
        var records = new List<StoreRecord>(); long previous = 0; long size = 0;
        await foreach (var record in session.ReadCommittedAsync(ct).WithCancellation(ct))
        {
            if (record.Sequence != previous + 1 || !Enum.IsDefined(record.Kind) || (record.Payload.ValueKind != JsonValueKind.Object && !(record.Kind == StoreRecordKind.UserInput && record.Payload.ValueKind == JsonValueKind.String)))
                throw new InvalidDataException("Require a complete, ordered committed session snapshot.");
            previous = record.Sequence;
            size += JsonSerializer.SerializeToUtf8Bytes(record).Length;
            if (records.Count >= policy.MaximumRecords || size > policy.MaximumEvidenceBytes)
                return new(false, "Session evidence exceeds intake budget; no optimizer invoked.", []);
            records.Add(record with { Payload = record.Payload.Clone() });
        }
        var items = new List<HarnessWorkItem>();
        var claimed = 0; bool remaining = false;
        foreach (var item in negatives)
        {
            ct.ThrowIfCancellationRequested();
            var evidence = Extract(session.SessionId, item, records);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { policy = policy.PolicyId, evidence }, Json);
            var id = Convert.ToHexString(SHA256.HashData(bytes));
            var directory = Path.Combine(_root, id); Directory.CreateDirectory(directory);
            var marker = Path.Combine(directory, "claim.json");
            if (claimed >= policy.MaximumFeedbackItems && !File.Exists(marker)) { remaining = true; break; }
            FileStream claim;
            try { claim = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(marker))
            {
                var savedPath = Path.Combine(directory, "result.json");
                if (File.Exists(savedPath))
                {
                    var saved = JsonSerializer.Deserialize<HarnessWorkItem>(await File.ReadAllBytesAsync(savedPath, ct), Json)
                        ?? throw new InvalidDataException("Missing claimed work item.");
                    if (saved.Id != id || saved.Directory != directory) throw new InvalidDataException("Claimed work item identity mismatch.");
                    items.Add(saved with { Outcome = HarnessIntakeOutcome.AlreadyProcessed,
                        Reason = "Previously " + saved.Outcome + "; inspect persisted evidence before any explicit recovery or evaluation." });
                }
                else items.Add(new(id, HarnessIntakeOutcome.AlreadyProcessed, HarnessRoute.Investigate,
                    "Claim exists without a finished result; inspect it. Interrupted work is not automatically replayed.", directory, false, false));
                continue;
            }
            claimed++;
            await using (claim)
            {
                await claim.WriteAsync(bytes, ct); await claim.FlushAsync(ct); claim.Flush(true);
            }
            HarnessRoute route = HarnessRoute.Investigate;
            async Task<HarnessWorkItem> Finish(HarnessIntakeOutcome outcome, string reason, bool evaluation = false)
            {
                var result = new HarnessWorkItem(id, outcome, route, reason, directory, evaluation, route == HarnessRoute.Sdk);
                await PublishAsync(directory, "result.json", result);
                return result;
            }
            try
            {
                await PublishAsync(directory, "evidence.json", evidence);
                // Structural vetoes precede any host diagnosis or planner call.
                if (evidence.RequiresReconciliation)
                {
                    route = HarnessRoute.Reconcile;
                    items.Add(await Finish(HarnessIntakeOutcome.Routed, "Unknown or interrupted tool effects require reconciliation; no automatic replay.")); continue;
                }
                if (!evidence.Complete)
                {
                    items.Add(await Finish(HarnessIntakeOutcome.Deferred, "Incomplete execution evidence; collect missing records before optimization.")); continue;
                }
                var diagnosed = await _diagnoser.DiagnoseAsync(evidence, ct).WaitAsync(ct);
                ValidateDiagnosis(diagnosed, evidence);
                var diagnosis = diagnosed with { EvidenceSequences = Array.AsReadOnly(diagnosed.EvidenceSequences.ToArray()) };
                route = diagnosis.Route;
                await PublishAsync(directory, "diagnosis.json", diagnosis);
                var planner = route switch { HarnessRoute.Application => _application, HarnessRoute.Sdk => _sdk, _ => null };
                if (planner is null)
                {
                    items.Add(await Finish(HarnessIntakeOutcome.Routed, diagnosis.Reason)); continue;
                }
                var raw = await planner.ProposeAsync(evidence, diagnosis, ct).WaitAsync(ct);
                ValidateProposal(raw, evidence, route);
                var proposal = raw with { EvidenceSequences = Array.AsReadOnly(raw.EvidenceSequences.ToArray()), Changes = Array.AsReadOnly(raw.Changes.ToArray()) };
                ct.ThrowIfCancellationRequested();
                await PublishAsync(directory, "proposal.json", proposal);
                items.Add(await Finish(HarnessIntakeOutcome.ReviewReady,
                    route == HarnessRoute.Sdk ? "SDK patch proposal requires repository checks and code review; no code was applied." : "Application proposal requires isolated host evaluation and regression gates before activation.", true));
            }
            catch (OperationCanceledException)
            {
                items.Add(await Finish(HarnessIntakeOutcome.Cancelled, "Intake cancelled; claim retained, no automatic retry."));
                return new(false, "Cancelled; review claimed items before any explicit recovery.", items.AsReadOnly());
            }
            catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException)
            {
                items.Add(await Finish(HarnessIntakeOutcome.Failed, "Diagnosis/planning failed: " + ex.GetType().Name));
            }
        }
        return new(!remaining,
            remaining ? "Feedback item budget reached; remaining items were not processed." : "Feedback snapshot inspected; review work items and pending claims. Proposals remain unvalidated.", items.AsReadOnly());
    }

    private static HarnessEvidence Extract(string sessionId, MessageFeedbackItem feedback, List<StoreRecord> all)
    {
        var problems = new List<string>();
        var target = all.FindIndex(r => r.Sequence == feedback.RecordSequence && r.Kind == StoreRecordKind.ModelResponse);
        if (target < 0) return new(sessionId, feedback, [], false, false, ["Feedback target is not a committed model response."]);
        var start = all.FindLastIndex(target, r => r.Kind == StoreRecordKind.UserInput);
        if (start < 0) return new(sessionId, feedback, [], false, false, ["Missing user input anchoring this turn."]);
        var next = all.FindIndex(target + 1, r => r.Kind == StoreRecordKind.UserInput);
        var limit = next < 0 ? all.Count : next;
        var end = all.FindIndex(target, limit - target, r => r.Kind == StoreRecordKind.RunFinished);
        if (end < 0) { end = limit - 1; problems.Add("Missing committed run terminal."); }
        var records = all.GetRange(start, end - start + 1).ToArray();
        var pending = new HashSet<string>(StringComparer.Ordinal); bool reconcile = false;
        var effects = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            string? Text(string key) => r.Payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (r.Kind == StoreRecordKind.ToolCallStarted)
            {
                var id = Text("id");
                if (id is null || !pending.Add(id)) { problems.Add("Invalid tool start record #" + r.Sequence); continue; }
                effects[id] = !r.Payload.TryGetProperty("mayHaveIrreversibleEffects", out var flag) || flag.ValueKind != JsonValueKind.False;
            }
            if (r.Kind == StoreRecordKind.ToolCallCompleted)
            {
                var id = Text("id"); var outcome = Text("outcome");
                if (id is null || !pending.Remove(id) || !Enum.TryParse<ToolCallOutcome>(outcome, out var parsed) || !Enum.IsDefined(parsed))
                    problems.Add("Invalid tool terminal record #" + r.Sequence);
                if (outcome == nameof(ToolCallOutcome.OutcomeUnknown) || effects.GetValueOrDefault(id ?? "", true)
                    && outcome is nameof(ToolCallOutcome.TimedOut) or nameof(ToolCallOutcome.CancelledDuringExecution)) reconcile = true;
            }
            if (r.Kind == StoreRecordKind.RunFinished && (!Enum.TryParse<AgentRunOutcome>(Text("outcome"), out var runOutcome) || !Enum.IsDefined(runOutcome)))
                problems.Add("Invalid run terminal #" + r.Sequence);
        }
        if (pending.Count > 0) { reconcile = true; problems.Add("Tool starts lack committed outcomes."); }
        return new(sessionId, feedback, Array.AsReadOnly(records), problems.Count == 0, reconcile, problems.AsReadOnly());
    }

    private static void Validate(AutoHarnessPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy); ArgumentException.ThrowIfNullOrWhiteSpace(policy.PolicyId);
        if (policy.PolicyId.Length > 256 || policy.MaximumFeedbackItems is < 1 or > 128 || policy.MaximumRecords is < 1 or > 16384
            || policy.MaximumEvidenceBytes is < 1024 or > 16 * 1024 * 1024 || policy.Timeout <= TimeSpan.Zero || policy.Timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentException("Invalid intake policy.", nameof(policy));
    }
    private static void ValidateSequences(IReadOnlyList<long>? sequences, HarnessEvidence evidence)
    {
        if (sequences is null || sequences.Count == 0 || sequences.Any(s => !evidence.Records.Any(r => r.Sequence == s)))
            throw new InvalidDataException("Diagnosis/proposal must cite committed evidence in this turn.");
    }
    private static void ValidateDiagnosis(HarnessDiagnosis diagnosis, HarnessEvidence evidence)
    {
        if (diagnosis is null || !Enum.IsDefined(diagnosis.Route) || string.IsNullOrWhiteSpace(diagnosis.Reason) || diagnosis.Reason.Length > 8192)
            throw new InvalidDataException("Invalid diagnosis.");
        ValidateSequences(diagnosis.EvidenceSequences, evidence);
    }
    private static void ValidateProposal(HarnessChangeProposal proposal, HarnessEvidence evidence, HarnessRoute route)
    {
        if (proposal is null || string.IsNullOrWhiteSpace(proposal.Hypothesis) || proposal.Hypothesis.Length > 8192 || proposal.Changes is null || proposal.Changes.Count is < 1 or > 16)
            throw new InvalidDataException("Invalid proposal.");
        ValidateSequences(proposal.EvidenceSequences, evidence);
        if (proposal.Changes.Any(c => c is null || !Enum.IsDefined(c.Kind) || string.IsNullOrWhiteSpace(c.Target) || c.Target.Length > 1024
            || string.IsNullOrWhiteSpace(c.Content) || c.Content.Length > 65536 || (route == HarnessRoute.Sdk ? c.Kind != HarnessAssetKind.SdkPatch : c.Kind == HarnessAssetKind.SdkPatch)))
            throw new InvalidDataException("Proposal asset does not match its route or budget.");
    }
    private static async Task PublishAsync<T>(string directory, string name, T value)
    {
        var temp = Path.Combine(directory, name + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await JsonSerializer.SerializeAsync(stream, value, Json); await stream.FlushAsync(); stream.Flush(true); }
            File.Move(temp, Path.Combine(directory, name), overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
