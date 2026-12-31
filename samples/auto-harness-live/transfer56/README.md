# Study 56

`python3.12 verify56.py` recomputes comparisons from checked-in summaries without network or provider credentials. See the [report](../../../docs/auto-harness-history/study-56/README.md) for the two protocols and their limitations.

Full reproduction uses macOS sandbox-exec, Python 3.12, pytest 9.2.0, .NET 11 and a study directory at artifacts/transfer56. The study reused the offline dependency directory from study 55. The public repository omits provider responses, repository clones and installed dependencies. The scripts share the archived trace51 runner, evidence53 locator and verified46 provider client. Run scripts as separate processes because the imported runners use module-level paths.

* Sampling uses a clean directory with ranking.json and deps. Run corpus.py, select56.py, expand.py, qualify.py, freeze.py in order. The checked-in manifests are pinned. Use a separate checkout with fresh output paths for a new cohort.
* measure.py runs repeated original and perturbed tests. extension.py does this for the remaining qualifying projects. claims.py performs a separate audit with expanded assertion extraction. It never supplies the solver with new answers.
* Build samples/auto-harness-live in Release mode. For an authorized new live run, live56.py accepts direct, brief or online as its first argument. Only --live permits new billable calls. The second.py extension uses the same arguments after the first online ledger is complete. The client uses the configured study provider. Failed or interrupted requests keep their markers.
* score.py seals both cohorts before running the reserved tests. audit_choices.py reconstructs the dispatch history. replay.py selects from fixed-arm receipts with fresh local executions. Pipe preflight.py output to the Release sample executable with argument preflight56 for the default evaluator audit.
