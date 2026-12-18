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

`RepairAsync(id, model)` targets the catalog snapshot, skips the model if public and differential probes pass and returns a replacement only after replay. It does not write to the workspace or consult private scores. Use `Review` on a submitted replacement to independently count public, private and derived passes. A differential pass alone cannot certify correctness. Authoring time and tokens reduce the available campaign budget. Quality-based promotion also requires the configured gain on fully passing private tasks.
