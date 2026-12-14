using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>Where an evidence-backed issue belongs; a negative rating alone never selects an optimizer.</summary>
public enum HarnessRoute { Investigate, Reconcile, Environment, Preference, Application, Sdk }

/// <summary>Assets an application harness can change, or a review-only SDK code patch.</summary>
public enum HarnessAssetKind { Skill, SystemPrompt, ContextPolicy, ToolPolicy, CompletionCheck, SdkPatch, ExecutionExtension, Workflow }

/// <summary>A bounded, immutable snapshot of the committed turn associated with one feedback message.</summary>
public sealed record HarnessEvidence(string SessionId, MessageFeedbackItem Feedback,
    IReadOnlyList<StoreRecord> Records, bool Complete, bool RequiresReconciliation, IReadOnlyList<string> Problems);

/// <summary>Host-owned diagnosis. Referenced sequences must exist in this evidence packet.</summary>
public sealed record HarnessDiagnosis(HarnessRoute Route, string Reason, IReadOnlyList<long> EvidenceSequences);

/// <summary>Diagnoses actual execution evidence, independently of change generation.</summary>
public interface IHarnessDiagnoser
{
    Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken cancellationToken);
}

/// <summary>One proposed asset change. Content is inert review material, never executed or written to Target.</summary>
public sealed record HarnessAssetChange(HarnessAssetKind Kind, string Target, string Content);

/// <summary>An unvalidated proposal with explicit provenance; it grants no activation or code-writing authority.</summary>
public sealed record HarnessChangeProposal(string Hypothesis, IReadOnlyList<long> EvidenceSequences,
    IReadOnlyList<HarnessAssetChange> Changes);

/// <summary>Proposes application changes or an SDK patch for review. The SDK never executes this proposal.</summary>
public interface IHarnessChangePlanner
{
    Task<HarnessChangeProposal> ProposeAsync(HarnessEvidence evidence, HarnessDiagnosis diagnosis,
        CancellationToken cancellationToken);
}

/// <summary>Stable host policy identity participates in deduplication; change it when diagnosis/planning policy changes.</summary>
public sealed record AutoHarnessPolicy(string PolicyId)
{
    public int MaximumFeedbackItems { get; init; } = 16;
    public int MaximumRecords { get; init; } = 4096;
    public int MaximumEvidenceBytes { get; init; } = 4 * 1024 * 1024;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>Persistent intake outcome. ReviewReady proposals are not evaluated or activated.</summary>
public enum HarnessIntakeOutcome { Routed, ReviewReady, AlreadyProcessed, Deferred, Cancelled, Failed }

/// <summary>A local, deduplicated work item. Read evidence/proposal files before host evaluation or code review.</summary>
public sealed record HarnessWorkItem(string Id, HarnessIntakeOutcome Outcome, HarnessRoute Route,
    string Reason, string Directory, bool RequiresEvaluation, bool RequiresCodeReview);

/// <summary>Whether all current negative feedback was considered. Truncated feedback is never processed partially.</summary>
public sealed record HarnessIntakeResult(bool Complete, string Reason, IReadOnlyList<HarnessWorkItem> Items);

/// <summary>Conservative triage, not root-cause inference. Application/SDK optimization needs host diagnosis.</summary>
public sealed class ConservativeHarnessDiagnoser : IHarnessDiagnoser
{
    public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var route = evidence.Feedback.Category switch
        {
            FeedbackCategory.ServiceStability or FeedbackCategory.ResourceCost => HarnessRoute.Environment,
            FeedbackCategory.ProductInteraction => HarnessRoute.Preference,
            _ => HarnessRoute.Investigate,
        };
        return Task.FromResult(new HarnessDiagnosis(route,
            "Feedback category is a triage hint; host evidence is required before selecting an application or SDK optimizer.",
            evidence.Records.Where(r => r.Sequence == evidence.Feedback.RecordSequence).Select(r => r.Sequence).ToArray()));
    }
}
