# Automatic Skill evolution demo

Run without credentials:

```bash
dotnet run --project samples/evolution-auto -c Release
```

The deterministic client drives the real `ChatSkillCandidateGenerator`, engine, host checks, immutable store and automatic activation. Expected outcome: `Promoted`, revision 2, existing session still pinned to the original version. The result includes the ten scored executions; candidate generation is one additional client call.

For actual model execution and generation, configure `DOUGONG_PROVIDER_BASE`, `DOUGONG_PROVIDER_KEY`, `DOUGONG_PROVIDER_MODEL` and `DOUGONG_PROVIDER_PROTOCOL=anthropic` in the host environment, then:

```bash
dotnet run --project samples/evolution-auto -c Release -- --live --output <new-output-directory>
```

Thinking is explicitly disabled for this Anthropic demo. Keys are used only in memory. Choose a new output directory per run; reusing the same stored holdout must not reset it. Without `--output`, each run gets a fresh temporary directory. The program prints its path and retains evidence and journals for inspection. No packages, production Skills, or repository files are activated by this demo.

The initial instruction deliberately ignores duration units. The generator receives only observed development failures, and the evaluator keeps expected answers private. This is a fault-injected integration test, not a real task benchmark or proof that the candidate improves over a bare model. Production hosts must supply their own fresh tasks, actual execution, checks and isolation. See [the integration guide](../../docs/evolution.md).
