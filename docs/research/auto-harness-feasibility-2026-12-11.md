# Auto Harness feasibility for Dougong

Research date: 2026-12-11. This review used the deep-research workflow, official source code, and the current local Dougong files. It did not run models, repeat evaluations, or change SDK code.

Dougong can support an Auto Harness system: agents can inspect execution evidence, propose and implement changes, test them, and deliver versioned packages or code-review changes. Dougong already has substantial control mechanisms, but a complete autonomous delivery workflow and reliable improvement on real tasks remain unproven.

## What the reference implements

Here, “post-training” means improving the agent's harness. It does not mean updating model weights.

The official [JiuwenSwarm command reference](https://github.com/openJiuwen-ai/jiuwenswarm/blob/develop/docs/en/SlashCommands.md) describes two delivery paths:

- Expert Harness: generate a local harness extension package.
- Meta Harness: change base harness code and submit a PR, with repository configuration.

These have executable source paths. The [Meta task pipeline](https://github.com/openJiuwen-ai/agent-core/blob/develop/openjiuwen/rsi/harness_rsi/auto_harness/pipelines/meta_evolve_pipeline/meta_evolve_task_pipeline.py) runs implement, verify, commit, and publish stages. A failed stage stops the task. The [Expert task pipeline](https://github.com/openJiuwen-ai/agent-core/blob/develop/openjiuwen/rsi/harness_rsi/auto_harness/pipelines/extended_evolve_pipeline/extension_task_pipeline.py) runs implement, verify, and activate stages.

The [verification code](https://github.com/openJiuwen-ai/agent-core/blob/develop/openjiuwen/rsi/harness_rsi/auto_harness/stages/verify.py) executes checks and supports bounded repair. Expert verification can generate acceptance tests once and repair code against those same tests. The [PR publisher](https://github.com/openJiuwen-ai/agent-core/blob/develop/openjiuwen/rsi/harness_rsi/auto_harness/stages/publish_pr.py) has a real push/PR path and can build a description from recorded commit and check facts when model output fails.

Activation is a host-policy boundary. The [Core activation stage](https://github.com/openJiuwen-ai/agent-core/blob/develop/openjiuwen/rsi/harness_rsi/auto_harness/stages/activate.py) emits an accept/reject interaction and waits for a decision before queuing a configuration. With no host agent, it can report stage success while skipping hot loading. A stage result alone therefore does not prove adoption.

The old `openjiuwen/auto_harness` location is a compatibility entry. Current implementation lives under [`openjiuwen/rsi/harness_rsi/auto_harness`](https://github.com/openJiuwen-ai/agent-core/tree/develop/openjiuwen/rsi/harness_rsi/auto_harness).

## Dougong: current implementation

| Area | Verified implementation | Remaining boundary |
| --- | --- | --- |
| Evidence intake | Committed-session evidence, completeness checks, routing, persistent work-item deduplication | Built-in diagnosis is conservative triage; domain root-cause inference needs an implementation |
| Application harness | Skill, system prompt, context policy, tool policy, completion checks; actual runtime assembly | The host supplies tools and domain execution logic |
| Evaluation | Development observations, passed-check protection, previous rejected attempts, real candidate execution | Host evaluators determine task validity and evidence quality |
| Promotion | Quality, per-check regression and resource gates; one-use held-out evaluation; optional CAS activation | Existence of this branch does not prove real improvement |
| Versions | Immutable content hashes, validation, session binding, atomic activation and rollback | Production health monitoring is separate |
| Source changes | Model-generated diff from pinned source; baseline/candidate clones; allowlisted files and host-owned checks | Validator ends at review-ready materials; source changes are not yet connected to the full behavior-evaluation and delivery workflow |
| Delivery | Versioned bundles, candidate diff, logs, plan and review report | No automatic PR creation or NuGet publication was found in the audited path |

Local sources:

- [Intake](../../src/Dougong.Evolution/AutoHarnessIntake.cs), [contracts and conservative diagnosis](../../src/Dougong.Evolution/AutoHarnessContracts.cs).
- [Runtime assembly](../../src/Dougong.Evolution/HarnessBundles.cs), [evolution engine](../../src/Dougong.Evolution/HarnessEvolutionEngine.cs), [version store](../../src/Dougong.Evolution/HarnessBundleStore.cs).
- [Model optimizers and patch planner](../../src/Dougong.Evolution/ChatHarnessOptimizers.cs), [source patch validator](../../src/Dougong.Evolution/SdkPatchValidator.cs).

Application experiments currently let the model select host-implemented execution parameters. This shows strategy/configuration optimization. It does not show that the model independently wrote a new executable tool or execution policy. The separate source-patch planner is a real code-generation mechanism, but it needs integration with behavior evaluation and delivery.

## Real-effect evidence

- [v14](../../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v14.md): eight complete real task executions; baseline 3/4 and candidate 3/4. A previously passing compilation check regressed. Result: `NoImprovement`; no promotion or held-out evaluation.
- [v15](../../spike/Dougong.Evolution.Experiment/RESULTS-real-harness-v15.md): seven attempts, six complete. An HTTP response was interrupted and final output usage was unknown. Result: `BudgetExceeded`; original revision retained and held-out tasks unused. This incomplete batch supports neither a positive nor a negative quality conclusion.

The latest report records 118 Evolution tests passing. This research did not rerun them. Mechanism tests, successful delivery, and improved task outcomes are different evidence categories.

## Recommended architecture

Keep evolution as an optional SDK component. Do not require every SDK user to adopt a complete platform.

| Component | Responsibility |
| --- | --- |
| SDK control kernel | Typed evidence, proposal, candidate and result contracts; budgets; persistent stages; version and activation rules |
| Improvement agent | Diagnose evidence, state a testable hypothesis, implement assets or a source diff, and repair within limits |
| Host adapters | Task sources, authoritative evaluators, model/pricing, repository scope, execution environment and delivery credentials |
| Independent evaluator | Same frozen tasks and resource rules for baseline and candidate; protected tasks; held-out feedback isolation |
| Delivery adapters | Installable harness package or PR draft, including hashes, base revision, checks, measured results and rollback data |

Application extensions and SDK changes need different delivery paths. A package may contain declarative assets or executable extensions; the latter need compatibility and execution boundaries. SDK code changes should use the repository's CI and review process. A local Git clone is not an OS sandbox; the host owns container/VM execution where needed.

## Highest-value next implementation

1. Define a versioned executable Harness extension contract. Include tools, context assembly, execution/recovery and completion hooks, not only prompt text. Establish the loading and compatibility model before choosing ZIP or NuGet packaging.
2. Connect source-patch verification to frozen real behavior evaluation. Build and regression checks are prerequisites, not substitutes for quality and resource measurement.
3. Add a persistent campaign coordinator: intake → diagnosis → pinned inputs → implementation → build/check → paired evaluation → delivery. Record interrupted stages without silently replacing an original frozen batch.
4. Add package and PR delivery adapters. First produce a locally consumable package and complete PR materials; remote actions follow the host's authorization policy. Verify actual package loading, rather than treating a written manifest as adoption.
5. Extend to cross-session issue aggregation, reusable success/failure experience, scheduling and production health checks after the first complete delivery workflow works.

Use three acceptance levels:

- **Mechanism:** a model produces an actual executable change, independent checks execute, a package or review change is delivered, and cancellation/recovery/rollback work.
- **Real effect:** frozen real tasks and protection cases improve under unchanged quality and resource gates, followed by independent held-out acceptance.
- **Generalization:** fresh task families and repeated runs retain the benefit. This is required before claiming reliable continuous autonomous improvement.

For the first complete example, use the observed truncated-output/submission failure as a candidate Harness issue. Require a generated execution/recovery change, rather than selecting only a predefined profile. Freeze the failure reproduction and protection cases before generation; report rejected and interrupted runs as recorded outcomes. Do not lower promotion gates to make the demonstration succeed.

## Unresolved

Official links above point to the mutable `develop` branch, not a pinned commit. Source existence was checked; the official system was not executed and its quantitative benefits were not independently verified. Agent-generated acceptance tests can share blind spots with generated code; this review found insufficient evidence to claim the reference has or lacks an independent held-out protocol.

Dougong's audit describes the current working tree, which contains uncommitted changes. No claim is made that these capabilities are already released packages. The host must also preserve dataset identity and provenance: renaming an old held-out set does not make it new.
