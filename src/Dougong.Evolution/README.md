# Dougong.Evolution

HarnessService coordinates model-generated grading criteria, independent calibration, pinned execution, development-only optimization, one-use validation, local package activation and rollback. See the [service guide](https://github.com/zhanghaojie513/Dougong/blob/main/docs/harness-service.md). The host supplies trusted references, replay-safe tools, usage accounting and a private data directory. Enrolled inputs, outputs and evaluation evidence are persisted locally. Evaluation can incur additional model charges.

Applications can also use the lower-level interfaces independently. SdkSourceCampaign and GitHubDraftDelivery require separate host-approved source, checks and delivery configuration.

## Feedback and execution evidence

`AutoHarnessIntake.ProcessAsync(IAgentStore, IMessageFeedbackStore, AutoHarnessPolicy)` joins current negative feedback to the corresponding committed turn, diagnoses through `IHarnessDiagnoser`, and routes issues to application changes or review-only SDK patch proposals via `IHarnessChangePlanner`. Application proposal kinds include Skill, system prompt, context policy, tool policy and completion check. Application proposals can enter `HarnessEvolutionEngine` through `ApplicationProposalOptimizer`; `HarnessBundleStore` atomically versions/pins/activates prompt, context, tool and completion policies together. Hosts supply actual domain checks and execution isolation.

Missing execution evidence is deferred. Unknown/interrupted tool effects require reconciliation before diagnosis; feedback categories alone never select an optimizer. Feedback and run records are snapshotted with record/byte/time budgets. A private content-addressed work item preserves evidence, diagnosis, proposal and outcome, with exclusive claims preventing duplicate planning across instances. Interrupted claims are not automatically retried. `ReviewReady` does not mean evaluated, approved, or active. SDK patches can enter `SdkPatchValidator` for pinned-clone repository checks; code review is still required. Intake itself never writes original code or asset targets.

Use `ConservativeHarnessDiagnoser` for triage only, `EvidenceHarnessDiagnoser` for committed tool and build signals, or provide a host diagnosis grounded in cited record sequences. Sequence existence cannot prove root-cause reasoning. Keep evidence private and call `HarnessEvidenceRedaction.Redact` before sending it to any model. Feedback and session snapshots are not a joint transaction; recheck applicability before adopting a proposal. The host owns callback termination and storage permissions. See [the repository integration guide](https://github.com/zhanghaojie513/Dougong/blob/main/docs/auto-harness.md) for limits and remaining work.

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

Package validation compares this library with the `0.2.0-alpha.10` baseline in `artifacts/baseline/Dougong.Evolution.nupkg`. Package creation and publishing remain a separate host/release decision.

## Cross-session intake, redaction and scheduling

`HarnessEvidenceRedaction.Redact` removes common secrets, tokens, connection strings and email addresses from text, JSON payloads and evidence packets. `ChatSdkPatchPlanner`, `ChatHarnessBundleOptimizer` and `ChatExecutableHarnessPatchPlanner` apply that filter before a model call. Keep the original intake files private. Redaction is a filter, not a proof that a payload is safe to send.

`EvidenceHarnessDiagnoser` routes from committed tool and build records. Failed tools can route to Application, and source or build faults can route to Sdk. These are hypotheses. Sequence citations still cannot prove root-cause reasoning. `ConservativeHarnessDiagnoser` remains the default triage that never selects an optimizer from feedback alone.

`HarnessTaskFactory.FromEvidence` copies a completed turn's user input into a `HarnessEvaluationTask`. Incomplete or unreconciled turns yield no task. The host still supplies the execution environment and checks.

`AutoHarnessAggregator` reads finished intake directories and clusters the same signal across two or more sessions. Cluster membership does not prove a shared root cause. `AutoHarnessScheduler.ProcessAsync` runs intake for a host-supplied session list, writes durable `stats.json`, and returns the aggregate report. `RunAsync` repeats that pass on a host interval. Interrupted claims are not retried. Neither type activates a bundle or writes source.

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

`ChatSdkPatchPlanner` proposes source diffs from host-provided pinned code and cited evidence. It redacts common secrets in evidence and diagnosis text before the model call, then still cites the original committed sequences. `SdkPatchValidator` applies only allowlisted text changes in two fresh local clones, runs predeclared host commands on baseline/candidate, checks regression improvement, preserves original dirty source, and exports diff/logs/review.md. It never applies/commits/pushes to the original repository. Directory isolation is not an OS sandbox.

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

## Multi-file project evaluation

`HarnessProjectCatalog` accepts frozen JavaScript projects. Supply 2–8 editable files named after their functions, a requirement, public input/output examples, and private tests covering every module. Files share a JavaScript scope in manifest order. Each function takes a JSON value and returns a JSON value. Each test runs in a fresh resource-constrained Jint engine without CLR bindings. Use small pure functions and trusted manifests. The interpreter runs in-process and does not provide OS-level isolation.

```csharp
var catalog = new HarnessProjectCatalog(projects);
var service = await catalog.OpenAsync(directory, configurationId, model, meter, ct);
foreach (var id in holdoutIds)
    await service.ReserveAsync(catalog.Example(id), ct);
foreach (var id in developmentIds)
    await service.ServeAsync(Guid.NewGuid().ToString("N"), catalog.Example(id), ct);
var cycle = await service.AdvanceAsync(ct);
if (cycle.Stage == "Promoted" && cycle.RunId is { } parent)
{
    var result = await service.EvaluateProjectTransferAsync(parent, unusedProjectDomains, ct);
    Console.WriteLine(result.Outcome);
}
```

The standard 10-task development window needs three failures and two reserved projects before optimization. All examples must be independent. Supply at least two disjoint domains in the transfer map (project ID to domain name). Transfer consumes its own test identities and evaluates both frozen versions without changing the active revision. Budget for the additional model requests. Only use code approved for model access and local retention.

The exact review receipt, source provenance, and hidden behavior are separate mandatory checks. Inspect each check before attributing gains to code quality. Use `CountPassed` to recheck persisted project files offline. See the repository's docs/auto-harness.md for the dated experiments.

### Public boundary checks for project tasks

A host may attach a transformation to a public example, for instance
`new HarnessBehavior("split.js", JsonSerializer.SerializeToElement("ab"), JsonSerializer.SerializeToElement(new[]{"a","b"})) { Relation = "rename-symbol" }`.
Use `HarnessBoundaryChecks.Generate(project.Examples)` to preview checks before registration.

* `rename-symbol` requires a consistent substitution of a data letter in input and expected string values, including nested values. Object keys stay fixed. Use only if the chosen letter is never a literal marker. These are code point tests, not grapheme segmentation.
* `permutation` assumes reversing and rotating an array preserve the result.
* `idempotent` requires the same output after duplicating the entire input array or repeating each element. Ordinary function idempotence alone is insufficient.

The SDK checks the initial snapshot, records failed probe indices, and checks the submitted modules against the same probes. Staged repair can show a derived public counterexample and accept one correction before sealing. Private probes stay outside model feedback. All submissions still need the original private checks, provenance and exact receipt. Keep the local `boundaries` directory alongside executions when auditing a campaign. A failed-attempt index alone does not establish successful repair.

### Infer project relations from public behavior and foreground traces

Use the previous effective catalog (including any inferred relations) with its local service directory. Only use trusted local host records. History contains submitted code and execution metadata and should stay local.

```csharp
var history = await previousCatalog.ReadDevelopmentHistoryAsync(previousServiceRoot, ct);
var plan = HarnessRelationInference.Infer(freshProjects, history, ct);
var nextCatalog = new HarnessProjectCatalog(plan.Projects);
```

For direct host integration, use `HarnessProjectCatalog.WithInference(freshProjects, history, ct)` to retain the decision alongside each boundary report. Freeze the resulting catalog before enrollment. The method checks foreground binding, receipt hash, successful tools and reproducible failure. It excludes reserved trials and removes free-text feedback. A trusted history file is still required for provenance. Hashes alone do not authenticate a file.

The current rules recognize selected English and Chinese cues, a consistent public transformation, and executable controls on the original snapshot. For a single text seed, a replayed failure plus two passing BMP controls and failing supplementary probes are required. For integer arrays, two public observations must support reordering or repetition. Conflicts and unsupported transformations abstain. Original and candidate use identical frozen checks. This finite family cannot infer arbitrary business rules or prove their validity on every input.

### Synthesize executable integer verifiers

Use `HarnessVerifierSynthesis.Infer(projects, ct)` to inspect proposed programs. Use
`HarnessProjectCatalog.WithSynthesis(projects, development: history, ct: ct)` to freeze them for execution.
The history argument is optional. When supplied, ordinary relation inference is applied to the remaining modules.

Supply direct public examples of nonempty signed integer arrays and integer results. Include multiple prefixes of two or more sequences. An edge is a pair of public examples where the second input appends one item to the first. Provide at least eight edges with different starting values, diverse lengths, positive and negative values. Enumeration uses the first two thirds of edges in manifest order. The remaining edges must confirm the prediction. For extrema include both positive and negative record magnitudes in the confirmation portion. Insufficient or contradictory observations result in no new check.

The SDK enumerates short expressions in a restricted stack language. A decision such as
`append-v1:p x last - abs +` predicts the new value by adding the absolute change between consecutive readings to the previous output. Evaluate the program without its prefix using
`HarnessVerifierSynthesis.Evaluate("p x last - abs +", previous: 11, item: -4, length: 3, last: 9)` (24).
Operands are `p`, `x`, `last`, `n` (previous length), `index` (one-based appended index) and `1`.
Operations include checked arithmetic, square, absolute value, positive indicator and extrema. The interpreter accepts at most six instructions and rejects values outside the JavaScript safe integer range. No shell, model-generated scripts or external programs are invoked by the interpreter.

Each accepted program emits six checks. The catalog reconstructs the program before accepting serialized checks and caches the probes for the session. Existing private tests and the exact delivery receipt remain mandatory. A fit to a finite sample does not prove the recurrence for arbitrary inputs. Validate against independent business rules before wider deployment.

### Structured verifiers and tool traces

Use `HarnessProjectCatalog.WithSynthesis(projects, history)` to infer bounded programs from public examples. `HarnessStructuredVerifier.Learn` accepts a unique matching model and returns null on insufficient or ambiguous observations. Text maps Unicode scalars using singleton examples confirmed by composite strings. Object grouping infers key, value and reduction (collect, first, last, min or max). State machines infer single transitions and check observed multi-event paths before composing new paths. Unknown symbols or missing transitions cause abstention. The catalog reconstructs the program and its probes from public examples and checks the program digest. Private labels do not train these programs.

Optionally call `catalog.WithToolHistory(approved)` **and use the returned catalog**. Supply 3–32 distinct trusted host evaluations with matching successful linear paths. The SDK checks call order, invocation IDs, successful results and the last tool content against the host receipt. It permits one host-confirmed discarded submission immediately before the final call. The assistant's final output still has a separate reference check. A path digest binds the catalog to the protocol. History is a trust input, not authenticated by its digest. Branching workflows and arbitrary data dependencies between arguments are outside this verifier.

### Cross-module and tool data dependencies

Use `HarnessDataFlow.Infer` for a reproducible plan, or `HarnessProjectCatalog.WithDataFlow` with trusted successful evaluations and matching `HarnessProjectWitness` records to enable both checks. One-hop compositions use a public Via example or a unique producer whose outputs match at least three consumer inputs. The bounded consumer vocabulary covers equality over finite states, sorted own keys and Unicode scalar counts. Incomplete evidence is skipped. A narrow English requirement parser supports explicit contracts with sparse observations. Only a declared pass-through rule authorizes introducing previously unseen characters. Probes are derived from public data and screened for private overlap.

`HarnessToolDependencies.Learn` fits copy or SHA256 edges between host-projected fields with numeric step prefixes. It requires at least three distinct target values and one matching earlier field. Use fixed, trusted field projections. The project adapter authenticates historical inspect and receipt payloads against the approved trace hashes, reconstructs the successful submitted source from each historical receipt, and compares live arguments with the inspection and review receipt by module. History must come from a trusted host. A matching digest does not authenticate its origin. The tool-data, tool-path and final text checks remain separate. A failed final text check still fails the task.

### Recovery graphs

`HarnessRecoveryGraph.Learn` fits a bounded transducer from public string-array examples and routes known outputs to unique consumer inputs. Singleton events define starting states. Pairs define transitions. Longer observations must confirm the fit. Unknown edges, overlapping consumers, cycles between modules, and unsupported graph shapes produce no inference. Repeated signals may loop inside the state machine. The current implementation accepts up to 16 public observations, five event symbols and eight modules.

`Trace` returns ordered prefix checks. `Diagnose` also runs each stage on the expected predecessor output. A failed prefix with a passing isolated stage indicates upstream propagation. An isolated failure flags that stage for repair. A syntax error that prevents loading the shared module set can affect every comparison. The graph describes the observed value domain only.

`Draft` compiles a complete table to bounded JavaScript and checks public examples and graph probes. `Propose` can fill incomplete rows when exactly one of two hypotheses (latch or replace) matches the observations. This affects proposals only. The verifier never trains on those invented edges. A model must explicitly submit complete code via the normal tool. No draft changes the workspace, grants privileges or bypasses private scoring.

Use `HarnessProjectCatalog.WithDataFlow(...).WithRecoveryHistory(approved)` to also verify direct and retry paths. Supply three or more distinct host-approved examples per path. A retry requires a confirmed discarded attempt and a matching committed receipt. The recovery path is limited to one extra final tool invocation. `HarnessToolRecovery.RecoverReceipt` accepts a separately authorized original receipt for offline delivery repair after non-delivery checks pass. It cannot change a run's grade or repeat a tool action. Preserve the original transcript.

The local sample exposes `project-infer <manifest> --graph <new-directory>`, `project-propose <manifest> <new-directory>`, `project-review <inferred.json> <submission-directory>` and `project-recovery-replay <approved-history> <run-directory>`. Use trusted immutable local evidence. Keep raw model responses, credentials and historical witnesses out of distributable bundles.

### Open programming tasks

Use a trusted local reference implementation for single-file JavaScript tasks. The model writes a problem-specific input generator through `HarnessOpenVerifier.GenerateAsync`. Give it only a `HarnessVerifierRequest` with the public requirement and examples. Attach the returned program and a host-owned `function reference(input)` to `HarnessProject.OpenVerifier`. Return JSON null for out-of-domain inputs. Tasks whose correct result can be null need an explicit wrapper. Keep references, labels and generated programs outside the editable project.

`HarnessProjectCatalog.WithDataFlow` recognizes an all-open manifest and retains tool provenance checks. The constructor independently checks the reference on public examples, runs the generator twice in separate limited Jint engines, excludes duplicate and reserved inputs and checks deterministic labels. Each task must have 3–32 accepted probes. Do not mix these tasks with graph tasks. Two runs can detect some nondeterminism but cannot prove determinism. Use trusted manifests and process isolation for untrusted code.

`RepairAsync(id, model)` targets the catalog snapshot, skips the model if public and differential probes pass and returns a replacement only after replay. It leaves the workspace unchanged. After generation, a previously passing private case can veto the replacement. Private results are never sent to the repair model. Use `Review` on a submitted replacement to independently count public, private and derived passes. A differential pass alone cannot certify correctness. Authoring time and tokens reduce the available campaign budget. Quality-based promotion also requires the configured gain on fully passing private tasks.

### Consensus preview

For deterministic single-result tasks, generate a verifier from public data alone.

```csharp
var request = new HarnessVerifierRequest(task.Id, task.Requirement, task.Examples);
var verifier = await HarnessConsensus.GenerateAsync(request, model, ct);
var catalog = new HarnessProjectCatalog([task with { OpenVerifier = verifier }]);
var proposal = await catalog.RepairAsync(task.Id, model, ct);
```

Use an empty Tests array for diagnostic use only. OpenAsync requires independent scoring. Separate calls write inputs, two solvers and a predicate. Calibration and a deciding vote are bounded to eight total calls including initial authoring. Each witness runs twice per verdict. The predicate must accept a corroborated answer and reject null, a same-type mutation and any dissenting answer. A null result means abstention. Require 6–32 distinct new checks. The same model can repeat a misconception across calls, so retain independent scoring and review the input domain. Keep generated programs in an isolated process.

Regressions counts previously passing public, generated and private cases lost by the proposed change. Any loss blocks delivery even if the total improves. FailedAfter counts public and generated failures only. HasIndependentTests indicates availability of private scoring, without certifying a pass.

### Independent scoring preview

For tasks with externally confirmed outcomes, use a pinned case file instead of an executable reference. Public projects contain two examples, a single JS module and empty Tests. The optional OpenVerifier must use consensus mode.

```csharp
var catalog = HarnessProjectCatalog.WithIndependentScoring(
    publicProjects, File.ReadAllBytes(caseFile), approvedSha256, ct);
var service = await catalog.WithVerifiedToolFlow(traces, links)
    .WithRecoveryHistory(recovery)
    .OpenAsync(root, configurationId, client, meter, ct);
```

The case file is a JSON array of HarnessIndependentEvidence records. Each contains Id, Source, Requirement and 12–72 ordered Cases. Use a distinct, versioned source identity for each task. Rows 1–2 must match the public contract. Rows 3–8 provide development feedback. The remaining 4–64 are withheld for scoring. Choose the order and approve the uppercase SHA-256 digest before running the model. Store the pin outside the writable workspace. A digest detects changes, and cannot establish that the source is correct or independent. Never approve answers generated by the same model as independent observations.

The SDK rejects mismatched bindings, repeated inputs, repeated suites and disagreements between the supplied consensus and observed labels. A verifier may abstain. Its votes cannot replace private scores. Keep AuditConsensus and ReplayCases out of the agent tool surface. They support offline review only. Automatic activation uses the existing one-use validation and resource gates. An accepted version changes the isolated Harness bundle only.

### Local repair preview

After independent scoring with structural review enabled, call `WithRepairExperience(bytes, approvedSha256)` before attaching verified tool flow and recovery history. The history digest becomes part of the catalog identity. `ExportRepairExperience` accepts a finished main journal and a trusted boundary reader. It selects only candidate development rows and checks the generated public probes against the catalog. Use the latest candidate per task. Do not use the current task IDs in training. The host must also exclude aliases and underlying source overlap.

The SDK selects prior rejected submissions by the JSON types of failed public outputs. It supplies type-specific review hints, without past solutions, private cases or historical model text. The upper median historical token usage, bounded to 4,000–12,000, sets a soft target. Before submission each generation reserves 3,072 output tokens plus a quarter of the remaining target on initial calls or an eighth on repair, respecting a lower caller limit. Prompt tokens, minimum allocations and provider behavior can exceed the target. The original campaign and promotion gates still apply to actual usage.

A rejected single-module implementation stays in the attempt only. The one retry accepts full code or a module string such as `@@["return 0","return x*2"]`. The SDK requires a unique nonempty exact match. It reconstructs the entire module and runs the existing checks. The receipt contains full final source. Tool linkage independently replays the replacement. No patch can authorize delivery or bypass host grading.

### Failure localization and replay

`DiagnoseLocal` takes a single-module candidate and returns failed public indices, observed error classes, and a possible edit. A bounded search tries comparison, rounding and decimal coefficient changes individually. A patch needs a unique anchor and must pass every visible check in the normal JS engine. Multiple plausible edits or exhausted search cause abstention. A diagnostic category describes the observed mismatch. Only a successful counterfactual links a particular edit to the public failures. Private behavior remains an independent veto.

`LearnRepair` replays a completed development source against public observations. New records associate failure class with a hash of input structure. For proportional numeric mappings the library checks a fixed family of rounding hypotheses. Two distinct archived tasks must support that repair strategy before `PreviewRepair` offers it on another task. The factor and precision are inferred again from that task's public data. No previous source or numeric coefficient is carried over. This is a restricted repair family, not arbitrary code synthesis. Old type-only records still support legacy hints.

For isolated open projects, the host snapshots `attempts/<id>.json` before private scoring. Arguments, recovered source, per-case public failures, alternative edits, budgets and the native response can contain sensitive data. Keep the directory private. Interrupted workflow calls have a separate `interrupted` record if the host can still write. Recoverable evidence is limited to content delivered by the provider. Missing private results cannot be credited.

### Two-module repair preview

For two-file JavaScript projects, call `WithIndependentScoring(..., structuralReview: true)` with two direct examples, six additional public checks, and independent private cases. Each module needs three public direct checks and private direct coverage. Both partitions must also exercise composition through `Via`. Pin an approved source archive with `WithModuleRepairs` before attaching verified tool and recovery histories.

`ExportModuleRepairs` reads a completed primary journal and accepted files from a trusted host. Only development identities and directly replayable public repairs are eligible. Review the exported source before sharing it with a model. Unlike the numeric strategy archive, this archive contains code. A digest protects the approved bytes and does not establish provenance.

`PreviewModules` tries whole functions with renamed fields and input conversions that fixed earlier failures in isolation. `PreviewSubmissionRepair` preserves passing files. Ambiguous matches and failed compositions yield no proposal. The model still submits all files. Private scores and the original promotion rules remain independent. See [P1 results](../../docs/auto-harness-history/auto-harness-p1-results.md).

参见 [P2 编辑范围收缩与迁移验收](../../docs/auto-harness-history/auto-harness-scope-results.md)，其中分别列出开发重放、独立保留和迁移成绩。

### Shared input contracts in repository repair

`RepositoryRepair.RunAsync` supports first-submission evaluation with `firstOnly: true`. Enable `boundary: true` together with reuse, normalization, binding and scope for matching Python and JavaScript JSON entry points. The SDK extracts visible declarations and binds explicit integer widths before requesting a positional contract. The model chooses parameter shapes, plus a common conversion when the specification leaves it open. The SDK emits bounded insertions and validates them in two separate clones. Missing usage, incomplete submissions and ambiguous tracked paths block acceptance. Callers must provide trusted checks and a suitable sandbox.

This mode targets synchronous, single-line declarations with positional arguments and a shared scalar type. Route general edits through the existing source repair path. See the [paired study](../../docs/auto-harness-history/auto-harness-paired-results.md).

[跨语言编解码与传输修复](../../docs/auto-harness-history/auto-harness-stream-results.md)记录了 Avro 与 Thrift 的首次提交、失败证据与资源门槛。

### 跨文件经验复用预览

`RepositoryCoordination.Learn` 从同一基线上的失败和成功提交提取已审阅的插入片段。调用方负责选择可移植的契约和片段，提供可信的本地检查器、证据目录和源码锚点。SDK 检查补丁摘要、基线、成功与失败的行为位图以及片段是否确实出现在成功补丁中。

使用 `RepositoryRepair.RunAsync` 时设置 `coordinated: true, firstOnly: true`，让 `reuse` 决定是否提供经验。关闭预检、绑定、范围裁剪和专用生成器，坐标由唯一前缀锚点确定。相同锚点的文件共享一次模型生成的插入内容，各自保留原缩进和声明。设置 `SharedAnchor` 与 `SharedContract` 后，只有需求包含该完整契约且有唯一对应历史时才预填该组。无匹配和多匹配都交给模型。未配置精确契约时，词项相似度只用于推荐。宿主仍须验证历史代码与目标语言、依赖和生命周期兼容。

[五文件经验开关实验](../../docs/auto-harness-history/auto-harness-coordination-results.md)包含实验边界和未通过的批次。

`SingleLineAnchors` 可将特定插入位置限定为第一行非空文本。适合声明前的单行注解、装饰器和导入。不得与共享实现使用同一锚点。完整模型输出保留在请求记录中。

### 从问题检索编辑位置

在隔离仓库评测中，设置 `Discover=true`、`Locations={}`、`AllowedFiles=[]` 和扩展关键字 `ExtensionKeyword`。SDK 在固定提交上检索 Python 函数，并向两组展示相同的候选声明。需求可以用空行和 `Delivery policy:` 单独标记调用策略。只有存在唯一匹配的失败与成功配对记录，并且能从策略提取唯一的 limit 加减常量时，SDK 才把该段交给已验证的装饰器处理。其余情况保留完整需求。历史源码及检查命令必须经宿主批准，生成结果只能在隔离环境运行。[验收边界与证据](../../docs/auto-harness-history/auto-harness-discovery-results.md)

### 上游缺陷定位预览

隔离评测清单设置 `Upstream=true`、`Locations={}` 和 `AllowedFiles=[]`。SDK 从固定树检索声明，追踪部分相对导入的返回调用。跨行替换需提供从指定行开始的连续原文，不能跨过未展示的代码。经验关闭时使用同一定位结果。详见[首次配对结果](../../docs/auto-harness-history/auto-harness-upstream-results.md)。

在此基础上设置 `SymptomOnly=true` 可从英文故障描述定位。SDK 在固定 Git 树上检索 Python 和 JavaScript 的生产声明，按词频、声明名、文件名、附近文档和引号内诊断信息排序。最多选取三个起点，再追踪静态返回委托。无需在问题中提供函数名。此模式仅允许提交可见源码行的普通替换，显式要求保留的单行分支只读。历史说明须有前后行为证据、问题词汇重合和旧代码依据。最多展示一条，允许不命中，不直接套用历史补丁。词法相似不能证明根因一致，仍需隔离验证。

故障描述模式的工具参数包含 `line`、`end`（包含两端的显示行号）、`anchor`（原始首行或连续原文块）和 `text`。当明确的多行原文块与替换行数相同且短于模型指定范围时，SDK 保留未提到的尾部。不得越过隐藏代码或相邻顶层声明。JavaScript 编辑合成后由 `RepositoryJavaScriptReview.Validate` 进行静态检查。对能解析且函数头唯一匹配的模块，检查新增语法错误、删除后仍引用的局部变量、直接把计算改为常量或将遍历替换成类型标签的行为。保守检查可能误拒，无法覆盖所有动态引用、性能问题或语义变化。

若历史修复的新增语句已唯一出现在可见代码中，且问题描述覆盖历史主题，SDK 可以指出该行供模型参考。歧义时不展示。该提示没有写入权限，复用是否有效仍看独立配对结果。

### Isolated agentic patch loop

Use `AgenticPatchCampaign` when one-shot source diffs are insufficient and the repair agent needs iterative exploration, reproduction and test-driven fixes inside a disposable clone at `plan.BaseCommit`:

- Runs a bounded `LoopAgentRuntime` + `ToolDispatcher` session with read-only repo tools (`list_files`, `search_code`, `read_file`), allowlist-restricted editing (`edit_file`, `revert_file`, `show_diff`), host-declared check execution (`run_check`) and explicit handoff (`submit_patch`).
- Requires every host check to pass on the latest working-tree diff hash before sealing (unless `RequireWorkspaceVerificationBeforeSubmit` is explicitly disabled), enforces token/round/check/time budgets and rejects missing usage.
- Independently re-verifies any sealed diff in two fresh clones via `SdkPatchValidator.ValidateAsync` before optional `ISdkPatchDelivery`. Directory isolation is not an OS sandbox.

### General collectible Harness plugins (`agent-plugin.v1`)

For executable Harness capabilities beyond `submission-continuation.v1`, package a .NET class library implementing `IHarnessAgentPlugin` using `HarnessExtensionPackages.CreateAsync(..., HarnessExtensionContracts.AgentPlugin)` and `ExecutableHarnessCampaignPlan { Contract = HarnessExtensionContracts.AgentPlugin }`:

- `LoadedHarnessPlugin.LoadAsync` verifies package/file SHA-256 digests and loads the plugin inside a collectible `AssemblyLoadContext`.
- `PinnedHarnessSession.CreateRuntimeWithPlugin` and `EvaluateCompletionWithPluginAsync` bind the verified plugin to a pinned runtime (contributing tools filtered by `AllowedToolIds`, pre-execution `IToolInterceptor`s, per-turn `UserContext`, and completion checks without allowing tool shadowing or host-check overwrites).
- `AgenticExecutablePatchPlanner` connects `AgenticPatchCampaign` into `ExecutableHarnessCampaign`, and `HarnessHostActivationGate` enforces an explicit host accept/reject confirmation before CAS activation.

### Meta behavior pairing and unified orchestration

- `MetaHarnessCampaign` chains `AgenticPatchCampaign` → two-clone `SdkPatchValidator` → optional `IMetaBehaviorEvaluator` (paired baseline/candidate development and one-use holdout behavior evaluation with zero per-task/per-check regression and resource gates) → fact-grounded `MetaPullRequestDraft` via `LocalMetaDraftDelivery` or opt-in `GitHubMetaDraftDelivery`.
- `AutoHarnessOrchestrator` bridges `AutoHarnessScheduler` issue clusters and `HarnessTaskFactory` work orders into host-registered Expert (`Application`) and Meta (`Sdk`) handlers with durable per-cluster deduplication and non-replaying interrupted claims.
