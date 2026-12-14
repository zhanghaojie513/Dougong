using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string PrecommitCompilationPolicyVersion = "precommit-build-shared-two.v1";
    private const string PrecommitCompilationPolicy = "For syntax-valid edit candidates, use at most the remaining independent-build slots (shared maximum two) before commit. Build failure rejects the entire edit and retains the original source hash. Exhausted slots fall back explicitly to syntax-only edits; no automatic compile guarantee. Verification remains capped at two, and combined compile attempts at four. No behavioral tests run during precommit checks.";
    private static string CompilationToolAdvice(string tool, bool enabled) => !enabled ? "" : tool switch
    {
        "apply_edits" or "replace_lines" or "replace_text" => " Budgeted precommit compilation: while an independent build slot remains, a syntax-valid candidate is built before commit. This shares the SAME two-call pool with build; compilation failure rejects the whole edit and returns diagnostics against candidate lines. Syntax/path/hash rejection uses no build slot. When both build slots are spent, edits use syntax checks only and return compilation.status=skipped-budget-exhausted; do not assume they compile. Precommit compilation runs no public/acceptance cases; still use verify_examples for behavioral feedback.",
        "build" => " Precommit candidate builds share this same maximum of two independent-build executions; they are not extra free builds.",
        _ => "",
    };

    private sealed partial class RepairTool
    {
        private async Task<object?> CheckCandidateCompilationAsync(string candidate, string retainedHash, CancellationToken ct)
        {
            if (state.CompileCandidate is null) return null;
            var candidateHash = Program.Hash(candidate);
            if (state.Builds >= 2)
            {
                state.LastCandidateCompilation = JsonSerializer.SerializeToElement(new { status="skipped-budget-exhausted", candidateHash, buildsUsed=state.Builds, buildsRemaining=0 });
                return null;
            }
            ++state.Builds;
            ProcessResult result;
            try { result = await state.CompileCandidate(candidate, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                state.CompilationInfrastructureFailure = "candidate-build-" + ex.GetType().Name;
                state.LastCandidateCompilation = JsonSerializer.SerializeToElement(new { status="infrastructure-error", candidateHash, buildsUsed=state.Builds, buildsRemaining=Math.Max(0,2-state.Builds) });
                return new { error="candidate-build-infrastructure-error", written=false, sourceHash=retainedHash, candidateHash, compilation=state.LastCandidateCompilation };
            }
            if (result.ExitCode < 0) state.CompilationInfrastructureFailure = "candidate-build-process-failure";
            state.LastCandidateCompilation = JsonSerializer.SerializeToElement(new { status=result.ExitCode==0?"passed":result.ExitCode<0?"infrastructure-error":"failed", candidateHash, buildsUsed=state.Builds, buildsRemaining=Math.Max(0,2-state.Builds), exitCode=result.ExitCode });
            if (result.ExitCode == 0) return null;
            var codes=Regex.Matches(result.Output,@"error (CS\d+):").Select(m=>m.Groups[1].Value).Distinct().ToArray();
            return new { error=result.ExitCode<0?"candidate-build-infrastructure-error":"candidate-build-error", written=false, sourceHash=retainedHash, candidateHash, compilation=state.LastCandidateCompilation, compilerCodes=codes, diagnostics=result.Output, candidateScopes=state.DiagnosticContext?SourceScopes(candidate):null,
                diagnosticContext=state.DiagnosticContext ? Regex.Matches(result.Output, @"\.cs\((\d+),\d+\):").Select(m=>int.Parse(m.Groups[1].Value)).Distinct().Take(6).Select(line => new
                { candidateHash, line, source=string.Join("\n", candidate.Split('\n').Select((text,index)=>new { text,index }).Where(x=>Math.Abs(x.index+1-line)<=3).Select(x=>$"{x.index+1}: {x.text}")) }).ToArray() : null,
                hint="No source changed. Diagnostics refer to the candidate. Repair declarations and their call sites together against the retained source hash. Remaining independent build slots are reported above; public verification is still separate." };
        }
    }
}
