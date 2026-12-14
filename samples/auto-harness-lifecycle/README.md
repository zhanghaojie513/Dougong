# Auto Harness lifecycle integration

```bash
dotnet run --project samples/auto-harness-lifecycle -c Release
```

The example retains a new temporary output directory and prints `result.json`'s location. Optional `--output <fresh-directory>` uses a caller-selected directory; it must be new.

- Application lane: actual Agent/store/feedback → non-Skill prompt proposal → original/candidate development and held-out checks → quality/resource gates → whole-bundle activation → old/new session execution → whole-bundle rollback.
- SDK lane: actual source-probe tool evidence in an Agent session → SDK patch planner → two fresh pinned Git clones → actual .NET builds and a regression failing before/passing after → review packet. The fixture source's uncommitted change remains unchanged.

Models are deterministic seams and the SDK regression is intentionally seeded in a private fixture repository. No remote model calls, production changes or publishing occur. Reported fixture tokens are simulated model usage, local provider cost is zero, and elapsed time is observed. This demonstrates executable mechanisms, not real-task generalization or production quality improvement.

See [API and limits](../../docs/auto-harness-lifecycle.md).
