# Task-scoped automatic context

`TaskContextAssembler` recalls enabled decisions in the exact current workspace for a nonempty task query. Pending candidates leave the previous enabled revision in effect; revoked decisions exit recall. Ranking uses lexical matches, descending score, then ordinal decision ID. Chinese queries use adjacent two-character terms. Empty queries do not enumerate decisions.

```csharp
var assembler = new TaskContextAssembler(decisions, handoffs);
var bundle = await assembler.AssembleAsync(new TaskContextRequest(
    workspace, currentUserInput,
    Handoffs: [new TaskContextHandoffReference("explicit-id", 2)],
    ExcludedKeys: ["decision:unrelated@1"], MaxChars: 8000),
    cancellationToken: cancellationToken);
```

Handoffs are read only by explicitly selected exact ID/revision, must be confirmed and intact, and are freshly inspected on each assembly. The optional inspector callback allows the host to add source-session verification. No unrelated historical handoff is automatically selected. A workspace-mismatched inspection is rejected.

The bundle preserves exact IDs/revisions, source locations and original excerpts (prefixes with `Truncated` when clipped). `UsedChars` is exactly the UTF-16 length of `UserContext`, including its non-authoritative wrapper and serialized JSON. It is not the provider HTTP request size or a token count. Empty results yield an empty prompt. Limits are 0–64000 characters and 1–20 items. Explicit handoffs precede automatically recalled decisions and are kept or omitted atomically, preserving complete structured content and current review warnings. Bounded binary search clips decision content and source prefixes without splitting surrogate pairs; metadata that cannot fit causes omission. `Omissions` reports excluded, unavailable/unconfirmed, item-limited, budget-omitted and budget-clipped records. Exclusion keys include the exact revision.

`LoopAgentRuntime.UserContext` is an optional init delegate called once per `RunAsync`. It supplies a temporary user message immediately before the unchanged current input. Retries/tool rounds reuse that run's snapshot. It is never committed to the session journal or passed to the summarizer; compaction rebuilds retain exactly one temporary message. Context token estimates are included in usage reporting and compaction reserves. Delegate failure ends the run explicitly; cancellation propagates. The host owns current-run lifecycle, workspace binding, policy controls and evidence display.

The desktop integration calls the assembler afresh every turn, clears state when beginning a new task, displays sources and budgets in its existing Context tab, and provides explicit handoff references and exclusions through IPC. Its checks exercise the actual runtime, store and tool approval path using a scripted model. The user approved SDK and desktop dependency version `0.2.0-alpha.5`; that release was published to NuGet. API baselines remained unchanged for the task-context work. The desktop has removed the external PowerContext integration and uses local decisions/handoffs without that service.


The desktop distinguishes optional associations from mandatory resume context. A resume is preflighted before session creation; if the complete handoff cannot fit the 8000-character budget, creation is rejected with an actionable message to shorten the handoff or select another available revision. An interrupted empty session is revalidated and its required policy reinstalled before the short first input is offered. The requirement is persisted and checked again before every model run, so a restored session cannot silently start with omitted material. An explicit user reconfiguration may remove the association.

Independent Linux verification of source SHA-256 `198f499426b747317f238a486982ce9acbadfdfb7f7a577452fe31e007263fd6` passed 21/21 checks. Removing handoff priority caused five behavioral failures; removing atomic omission caused two. Both mutations compiled successfully, and restoring the original source returned to 21/21 passing. Evidence is preserved in [the cloud verification report](task-context-cloud-verification.json). Loop, IPC and UI integration were separately exercised on Mac with scripted models.
