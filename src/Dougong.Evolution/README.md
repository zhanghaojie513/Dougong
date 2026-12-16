# Dougong.Evolution

HarnessService coordinates model-generated grading criteria, independent calibration, pinned execution, development-only optimization, one-use validation, local package activation and rollback. See the [service guide](https://github.com/zhanghaojie513/Dougong/blob/main/docs/harness-service.md). The host supplies trusted references, replay-safe tools, usage accounting and a private data directory. Enrolled inputs, outputs and evaluation evidence are persisted locally. Evaluation can incur additional model charges.

Applications can also use the lower-level interfaces independently. SdkSourceCampaign and GitHubDraftDelivery require separate host-approved source, checks and delivery configuration.

## Feedback and execution evidence

`AutoHarnessIntake.ProcessAsync(IAgentStore, IMessageFeedbackStore, AutoHarnessPolicy)` joins current negative feedback to the corresponding committed turn, diagnoses through `IHarnessDiagnoser`, and routes issues to application changes or review-only SDK patch proposals via `IHarnessChangePlanner`. Application proposal kinds include Skill, system prompt, context policy, tool policy and completion check. Application proposals can enter `HarnessEvolutionEngine` through `ApplicationProposalOptimizer`; `HarnessBundleStore` atomically versions/pins/activates prompt, context, tool and completion policies together. Hosts supply actual domain checks and execution isolation.

Missing execution evidence is deferred. Unknown/interrupted tool effects require reconciliation before diagnosis; feedback categories alone never select an optimizer. Feedback and run records are snapshotted with record/byte/time budgets. A private content-addressed work item preserves evidence, diagnosis, proposal and outcome, with exclusive claims preventing duplicate planning across instances. Interrupted claims are not automatically retried. `ReviewReady` does not mean evaluated, approved, or active. SDK patches can enter `SdkPatchValidator` for pinned-clone repository checks; code review is still required. Intake itself never writes original code or asset targets.

Use `ConservativeHarnessDiagnoser` for triage only, or provide a host diagnosis grounded in cited record sequences. Sequence existence cannot prove root-cause reasoning. Keep evidence private and redact it before sending it to any model. Feedback and session snapshots are not a joint transaction; recheck applicability before adopting a proposal. The host owns callback termination and storage permissions. See [the repository integration guide](https://github.com/zhanghaojie513/Dougong/blob/main/docs/auto-harness.md) for limits and remaining work.

Run `dotnet run --project samples/auto-harness -c Release` for real Agent/store/feedback integration with a deterministic model seam and a non-Skill completion-check proposal. This is integration evidence, not task quality evidence.

Optional Skill version management and bounded automatic evolution for a Dougong host. This package imports immutable content snapshots, verifies their hashes, explicitly changes the active version, rolls back the last change, and pins a version to each session.

The host can explicitly run `SkillEvolutionEngine` to generate, evaluate and automatically promote a candidate that passes its executable gates. Installing the package starts no background work. `ChatSkillCandidateGenerator` accepts a caller-owned `IChatClient`; the package has no provider-specific dependency or model-callable activation tool. Manual version management remains independently usable.

## Import, activate, and bind

```csharp
using Dougong.Evolution;

var storeRoot = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dougong", "evolution");
var store = new SkillVersionStore(storeRoot);
var version = await store.ImportFileAsync("skills/repository-repair/SKILL.md");
// Import alone never changes active state. The host owns the approval decision.
var current = await store.GetActiveAsync(version.Name);
var activated = await store.ActivateAsync(
    version, current?.Revision ?? 0, "Reviewed and explicitly approved by the host operator");

var session = await store.BindSessionAsync("persistent-agent-session-id", version.Name);
dispatcher.Register(session.CreateTool()); // instead of the normal SkillTool, not alongside it
runtime.SystemPrompt = hostSystemPrompt + "\n" + session.CatalogText;
```

Use the same `SessionId` when resuming a conversation. Reopening `BindSessionAsync` loads its existing durable binding, even if another version is now active. Use a new session ID when you intentionally want the current active version.

This minimal adapter binds one Skill per session object. It loads the verified snapshot into memory before returning the tool. Neither later pointer changes nor later edits to store files change that live copy. A reopened binding checks the stored snapshot again and fails if its bytes or manifest were corrupted.

The returned tool uses the existing `skill` ID and `{ "name": "..." }` schema. Its descriptor version includes the content hash. It reads no files during model calls and exposes no storage paths. `disable-model-invocation: true` is respected by both its catalog and loader.

Do not also set `runtime.Skills` to a mutable discovery source for the same Skill: that could advertise a different catalog. The sample uses the explicit pinned catalog and one registered pinned reader.

## Rollback and concurrency

```csharp
var active = await store.GetActiveAsync("repository-repair")
    ?? throw new InvalidOperationException("No active version");
var restored = await store.RollbackAsync(
    "repository-repair", active.Revision, "Operator requested rollback");
```

Activation requires a verified imported version and a nonempty reason. `expectedRevision` is a compare-and-swap precondition: zero means never activated. A stale revision throws `InvalidOperationException`; the host must read state and make a new explicit decision. It is not retried automatically.

Activating the already active version with the correct revision is an idempotent no-op. Rollback swaps current and previous versions and increments the revision. Repeated rollback therefore toggles the last two versions; explicitly activate a known earlier version for a different history choice. The first activation has no rollback target.

Concurrent writers use a per-Skill lock file and recheck the revision inside the lock, including between separate .NET processes. Lock waiting supports cancellation and has a ten-second limit. Pointer publication is an atomic file replacement after snapshot verification, so a failed or cancelled pre-commit operation retains the previous pointer. A caller should treat a returned activation as committed; no cancellation check is performed after the pointer replacement.

## Data and integrity

```text
<root>/
  versions/<name>/<SHA256>/SKILL.md
  versions/<name>/<SHA256>/manifest.json
  active/<name>.json
  sessions/<SHA256-of-session-id>/<name>.json
  locks/<name>.lock
  staging/<temporary-import-id>/
  runs/<run-id>/journal.json
  evaluations/<SHA256-of-skill-and-set-id>.json
```

Versions are addressed by uppercase SHA-256 of exact UTF-8 bytes, including newline style and an optional UTF-8 BOM. Names must be kebab-case with at most 64 characters; reserved device names such as `con` and `lpt1` are rejected on all platforms for portable storage. SKILL.md must declare a name, description, and nonempty body; the maximum size is 1 MiB. Invalid UTF-8 and malformed or mismatched store records fail rather than silently selecting another version.

Published version directories are never overwritten by this API. Hash and length checks run on reads, activation, rollback targets, and session opening. `ListVersionsAsync` returns verified records. Files left by an interrupted staging operation are never used as versions; stale temporary files may be removed by host maintenance when no writers are running.

The store is for a trusted host on a local filesystem. It is not a signature/authorization service and cannot authenticate a “human” caller or prevent an owner from rewriting both stored content and identities. Keep it outside model-writable paths and expose activation/rollback only through host-owned policy, never as a model tool. Atomic visibility is covered; power-loss durability of directory metadata and distributed/network filesystems are not promised. There is no deletion or garbage collector in this version, so old snapshots and bindings remain available.

## Run and verify

No API key is required. From the repository root, the complete optional-package check is `bash scripts/check-evolution.sh` (including a fresh package-only consumer). Individual commands:

```bash
dotnet run --project samples/evolution-manual -c Release
dotnet test --project tests/Dougong.Evolution.Tests -c Release
```

The sample uses the real Agent/dispatcher and a deterministic model seam. It demonstrates original/new session loading, rollback, and reopening a previous session; it does not claim to measure Skill quality or validate a remote provider.

This is a first optional package with no previous Evolution API baseline. Existing SDK API baselines are unchanged. Package creation and publishing remain a separate host/release decision; `0.2.0-alpha.6` was released to NuGet.

## Automatic optimization and promotion

```csharp
var plan = new SkillEvolutionPlan("repository-repair", "fresh-holdout-v1", "build-and-tests-v1",
    developmentTasks, validationTasks) // at least two tasks per disjoint split
{
    MaximumRounds = 3,
    Repeats = 2,
    MaximumTaskExecutions = 128,
    Promotion = SkillPromotionMode.Automatic,
    ProtectedFragments = ["Keep this essential instruction exactly."]
};
var engine = new SkillEvolutionEngine(store,
    new ChatSkillCandidateGenerator(hostChatClient), hostTaskEvaluator);
var result = await engine.RunAsync(plan, cancellationToken);
```

Import and activate the initial Skill first. The host implements `ISkillTaskEvaluator`: execute each request in a fresh context/workspace, run objective checks, retain evidence, and return `SkillTaskResult`. Expected answers stay with this evaluator. Treat incomplete builds, crashes or unfinished judges as `Completed=false`, not scored failures. Completed results require a host evidence reference. Subjective judges must receive blinded outputs in independent contexts. Opaque trial IDs alone do not blind a judge that can read `SkillMarkdown` or `Version`; the host must isolate that input from its judging step.

The generator sees only the retained Skill and observed development failures. It cannot see validation prompts or results through this API. Frontmatter (including routing/identity), protected fragments and existing resource references are preserved; new references/scripts/assets paths are rejected. Candidates are standalone SKILL.md snapshots, at most 32 KiB. Use manual version management for coordinated multi-file changes.

Each run first evaluates bare-model and original-Skill development baselines. At most three rounds each propose one failure-grounded hypothesis. Keep requires complete execution, no per-task/repeat regression against the retained version or bare baseline, and more passed task executions; an optional shorter-content tie is allowed by default. A fully solved development set is not rewritten. Two consecutive rejected proposals stop the loop. Development results are reused across rounds; this is a bounded engineering gate, not a statistical significance test.

Only the final retained candidate reaches validation. Validation is claimed persistently once per Skill and stable evaluation-set ID, including cancelled/incomplete runs. Original/final execution order alternates across repeats. Validation must complete with no per-task/repeat regression; strict validation gain is not required in addition to the development gate. Do not rename an old set to bypass reuse. The host owns dataset identity, fresh holdouts, evaluator correctness, and model/tool/budget consistency; SDK evidence strings cannot prove an evaluator really ran its checks.

Automatic mode atomically activates with the original revision as a CAS precondition. Another activation causes `ActivationConflict`, without retry. `CandidateOnly` returns `ValidatedCandidate` without switching. Rejection, incomplete evaluation, timeout or cancellation before commit retains active state. Already pinned sessions keep their versions. ContinuousAutoHarness accepts host health observations and rolls back its own managed revision when its failure threshold is reached. Manual rollback remains available.

Plans freeze their input collections and cap task executions (including bare runs), rounds, repeats and wall time. Callbacks receive cancellation; the engine stops waiting even if a callback ignores it, but the host must terminate its own workers and prevent lingering side effects. Journal contents include task prompts, feedback and evidence references: keep the store private and do not put secrets in them. If final journal publication fails after activation commits, the returned result still reports `Promoted` with a journal warning; it does not claim rollback.

Run `dotnet run --project samples/evolution-auto -c Release` for a deterministic complete loop. Its optional `--live` mode uses host provider environment configuration and real model calls (see repository docs). Both are fault-injected integration demos, not evidence that an arbitrary Skill improves real tasks.

Design inspiration: [Darwin Skill 3.0.2](https://github.com/alchaincyf/darwin-skill) by alchaincyf / 花叔 (MIT): behavioral results, bare baseline, development-only changes, one hypothesis, limited rounds, shorter ties and held-out acceptance. This adapts its human checkpoints into preconfigured host gates; it does not implement Darwin's rubric scoring, multi-judge voting, Git workflow or report-card tooling. No upstream source code is copied.


## Whole-bundle and SDK lifecycle

`HarnessBundleStore` imports content-addressed application bundles, verifies snapshots, atomically activates/rolls back the complete bundle and durably binds sessions. A bundle requires typed JSON context/tool/completion policies and can include prompts and immutable Skills. `PinnedHarnessSession.CreateRuntime` actually installs these policies on an Agent; `AcceptCompletion` keeps host acceptance separate from native completion.

`HarnessEvolutionEngine` runs original/candidate development evaluation, limited optimization and one-use independent validation. It requires nonregressing per-task quality/checks and predeclared duration/token/cost ratios, accounts for optimizer usage in campaign budgets, rejects missing usage under configured caps, and switches the whole bundle with CAS. It supports quality and resource-efficiency objectives. `ChatHarnessBundleOptimizer` generates tool-free JSON from development observations only; provider usage and host pricing determine reported cost, never model prose. Metrics are host evidence, not independently certified facts. Final in-flight calls can exceed a reported-use budget before cancellation; KnownCost/KnownTokens are not an invoice.

`ChatSdkPatchPlanner` proposes source diffs from host-provided pinned code and cited evidence. `SdkPatchValidator` applies only allowlisted text changes in two fresh local clones, runs predeclared host commands on baseline/candidate, checks regression improvement, preserves original dirty source, and exports diff/logs/review.md. It never applies/commits/pushes to the original repository. Directory isolation is not an OS sandbox.

Run `dotnet run --project samples/auto-harness-lifecycle -c Release` for executable feedback → bundle evaluation/activation/rollback and SDK generation → actual .NET regression verification → review material. It uses deterministic models and a seeded SDK fixture, not production improvement evidence. See `docs/auto-harness-lifecycle.md` in the repository for the host APIs, defaults, metric limitations and isolation boundary.

## Autonomous application workflow

Use `AutoHarness.OptimizeAsync(plan, exportableTools, ct)` with an isolated `HarnessBundleStore`, an optimizer `IChatClient`, a host `IHarnessBundleEvaluator`, a provider usage meter and a local delivery directory. Set the plan's promotion mode explicitly. The evaluator executes both versions under identical host limits and independently checks the caller-visible output. Supply `ExecutionEvidence = JsonSerializer.SerializeToElement(new { trace = run.Trace })` from a pinned session's `RunWorkflowAsync`. Only send redacted development prompts, evidence, feedback and bundle content to an authorized optimizer.

The SDK groups host failures by trace signal, asks the model to diagnose and choose a bounded change, validates development evidence references and tool scope, then evaluates the generated bundle. It may change tool availability, first-tool ordering, repeated-tool handling, post-tool guidance, system guidance or output routing. Request and output limits stay under host control. A valid proposal does not authorize execution of new code. Binary extensions use the separate executable campaign.

For machine-readable exports only, a host may allow specific result tools during planning and must separately authorize a dispatch result in each session. The direct-output policy retains the native transcript, sends a receipt to the model, and returns a separate JSON output only after native completion with one matching successful call and no failed calls. Verify content and provenance independently. Use the returned Output for the consumer and NativeText for transcript review. A workflow bundle requires RunWorkflowAsync.

The evaluation journal ends at ValidatedCandidate. The outer coordinator verifies a local harness.zip, writes a receipt, then uses the original activation revision for compare-and-swap when Automatic is requested. Check AutoHarnessResult.Activation for actual activation. A null activation means no switch. The package contains the policy bundle, manifest and evaluation summary. Consumers must verify the trusted receipt hash and bundle identity, register compatible approved tools and bind a new session. No registry or Git host is contacted for delivery.

See samples/auto-harness-live for the real provider example and independent audit.

## Transfer, monitoring and SDK delivery

Use HarnessEvolutionEngine.EvaluateTransferAsync with a validated parent run and at least two unseen host-defined domains. It reuses both immutable bundles, consumes new validation identities and applies resource and outcome gates independently in each domain. It never calls the planner or changes the active version.

ContinuousAutoHarness takes the serving store, coordinator, host plan provider, window size and failure threshold. Record host-verified scores against existing session bindings. RunAsync polls the durable window. Each optimization needs a fresh one-use evaluation plan. The supervisor owns only its own promotions and checks the revision before rollback. Old sessions retain their binding.

SdkSourceCampaign accepts bounded host-authorized paths and regression checks and generates anchored source edits. GitHubDraftDelivery is an opt-in transport using git and gh. It checks the base, validation evidence and patch hash, replays the patch in a clean clone, verifies the published tree and records the draft URL. Run checks in an isolated host with appropriate credentials separated from generated code. See samples/auto-harness-live for the host wiring.
