using System.Text.Json;
using Dougong.Agent;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private sealed partial class RepairTool(string name, RepairState state) : IAgentTool
    {
        private static object Schema(string tool, bool contractEvidence)
        {
            object text = new { type = "string" };
            object line = new { type = "integer", minimum = 1 };
            Dictionary<string, object> properties = tool switch
            {
                "read_file" => new() { ["path"] = text, ["start_line"] = line },
                "search_source" => new() { ["query"] = text },
                "submit_source" => new() { ["source_hash"] = text },
                "apply_edits" => new()
                {
                    ["source_hash"] = text,
                    ["edits"] = new { type = "array", minItems = 1, maxItems = 16, items = new
                    {
                        type = "object", properties = new Dictionary<string, object>
                        {
                            ["start_line"] = line, ["end_line"] = line, ["new_text"] = new { type = "string", maxLength = 64000 },
                        }, required = new[] { "start_line", "end_line", "new_text" }, additionalProperties = false,
                    } },
                },
                "replace_lines" => new() { ["source_hash"] = text, ["start_line"] = line, ["end_line"] = line, ["new_text"] = text },
                "replace_text" => new() { ["old_text"] = text, ["new_text"] = text },
                _ => new(),
            };
            if (contractEvidence && tool is "apply_edits" or "replace_lines" or "replace_text")
                properties["contract_evidence"] = new { type = "array", minItems = 1, maxItems = 32, items = new { type = "object", properties = new
                { id = text, status = new { type = "string", @enum = new[] { "covered", "gap", "uncertain" } }, reason = new { type = "string", maxLength = 300 }, quote = new { type = "string", maxLength = 500 } },
                    required = new[] { "id", "status", "reason", "quote" }, additionalProperties = false } };
            var required = properties.Keys.Where(k => tool != "read_file" || k != "start_line").ToArray();
            return new { type = "object", properties, required, additionalProperties = false };
        }

        private static string Description(string name, RepairState state) =>
            state.ReadFirst && name == "read_file" ? $"Read the next numbered page of {state.TargetFile}. Use the host-provided path and start_line."
            : state.TransactionalActions && name == "apply_edits"
                ? $"Edit {state.TargetFile} with one source_hash and 1..16 non-overlapping inclusive line ranges. new_text contains raw code without line numbers. Public checks run automatically before commit. Use one transaction for all related changes."
                : (name switch
        {
            "read_file" => "Read only SkillDiscovery.cs, HistoryTask.csproj or task.md. Optional start_line (1-based, default 1); up to 120 lines. Returns numbered content (line: text) and sourceHash of that file; do not copy line prefixes into edits.",
            "search_source" => "Find a nonempty literal query in SkillDiscovery.cs (ordinal, case-sensitive). Returns up to 20 matching lines, totalMatches and sourceHash. Read relevant ranges next.",
            "replace_lines" => "Replace inclusive start_line..end_line in SkillDiscovery.cs using source_hash from its latest read/search/edit. Rejects stale hashes. new_text is raw code without line numbers; empty deletes lines. Re-read after edits that shift line numbers.",
            "apply_edits" => "Atomically replace 1..16 non-overlapping inclusive line ranges in SkillDiscovery.cs with one source_hash. All coordinates refer to the SAME original source snapshot; new_text is raw code without line prefixes. Validates ALL ranges before one commit, preserves untouched lines/newline style, rejects stale hashes and overlaps without writing. Prefer this tool for multi-location repairs instead of separate replace_lines calls sharing an old hash.",
            "replace_text" => "Replace one unique exact old_text occurrence in SkillDiscovery.cs with new_text. On mismatch read/search again or use hash-checked replace_lines; no fuzzy matching.",
            "submit_source" => "FINAL handoff: freeze the current SkillDiscovery.cs using its exact source_hash and end model calls. MUST be the ONLY tool call in this response. Does not run tests or claim success; the host grades the frozen attempt independently, including when public checks still fail. No prose response is needed afterward. No path or case selector.",
            "verify_examples" => "Build and run only three fixed public examples. At most twice; no arguments.",
            _ => "Compile current source. At most twice; no arguments.",
        }).Replace("SkillDiscovery.cs", state.TargetFile, StringComparison.Ordinal)
            .Replace("HistoryTask.csproj", state.ProjectFile, StringComparison.Ordinal)
            + (name is "replace_lines" or "replace_text" or "apply_edits" && state.SyntaxGuard ? " C# syntax errors reject the ENTIRE edit without changing source or using a verification call. Combine dependent changes in one apply_edits transaction. Syntax validity is not compilation or behavioral success; run verify_examples." : "")
            + (name == "replace_lines" && state.AtomicEdits ? " For multiple ranges use ONE apply_edits call with a shared source_hash; never batch dependent replace_lines calls using the same old hash." : "")
            + (name == "read_file" && state.SupportFiles.Count > 0 ? " Additional read-only dependencies: " + string.Join(", ", state.SupportFiles) + "." : "");
        public ToolDescriptor Descriptor { get; } = new(name, name, state.TransactionalContractEvidence && name is "apply_edits" or "replace_lines" or "replace_text" ? "7-contract-evidence" : state.CompileCandidate is not null && name is "apply_edits" or "replace_lines" or "replace_text" or "build" ? "6" : state.TerminalSubmission ? "5" : state.SyntaxGuard ? "4" : state.AtomicEdits ? "3" : "2", Description(name, state) + (state.TransactionalContractEvidence && name is "apply_edits" or "replace_lines" or "replace_text" ? " Include contract_evidence for EVERY original O-id from host initial context, exactly once: {id,status,reason,quote}. Account for ALL clauses. Covered claims need an exact nonempty quote from the resulting CANDIDATE source; gap/uncertain may use empty quotes. Missing IDs, duplicates or invented quotes reject the ENTIRE edit before compilation; no source or build/public budget changes. This is source-bound self-reflection, NOT semantic validation; independent checks still decide success." : "") + (state.AdaptiveReview && name is "verify_examples" or "submit_source" ? " Public pass triggers a source-bound independent review of the original contract within the SAME total12 model calls (max2 reviews). Review gaps return actual feedback and block early submission while a verification slot and repair time remain; final failed attempts still freeze for independent acceptance. Review is not a behavioral oracle." : "") + CompilationToolAdvice(name, !state.TransactionalActions && state.CompileCandidate is not null) + (state.EarlyPublicFeedback && name is "apply_edits" or "replace_lines" or "replace_text" ? " After the first committed edit, the host immediately runs public checks using ONE of the existing two verification slots and returns actual publicFeedback. One slot remains for subsequent repair; no hidden tests or extra calls." : ""), JsonSerializer.SerializeToElement(Schema(name, state.TransactionalContractEvidence)));
        public ToolPermission DescribePermission(JsonElement arguments) => new(((state.SourceValidationRequired || state.AdaptiveReview) && name == "submit_source" || (state.CompileCandidate is not null || state.EarlyPublicFeedback || state.StageChecks is not null) && name is "apply_edits" or "replace_lines" or "replace_text" ? ToolAccess.Execute : ToolAccess.None) | (name is "read_file" or "search_source" ? ToolAccess.Read : name is "replace_text" or "replace_lines" or "apply_edits" or "submit_source" ? ToolAccess.Write : ToolAccess.Execute), true, state.CompileCandidate is not null && state.CandidateCompileDirectory is not null && name is "apply_edits" or "replace_lines" or "replace_text" ? [state.Work, state.CandidateCompileDirectory] : name == "submit_source" && state.SubmissionDirectory is not null ? [state.Work, state.SubmissionDirectory] : [state.Work], [], []);
        public ToolExecutionPlan DescribeExecution(JsonElement arguments) => ToolExecutionPlan.Serial with { Timeout = TimeSpan.FromSeconds(90) };

        private bool Valid(JsonElement args)
        {
            if (state.TransactionalContractEvidence || name == "apply_edits") return ToolSchemaValidator.Validate(Descriptor.InputSchema, args) is null;
            var schema = Descriptor.InputSchema;
            var properties = schema.GetProperty("properties");
            if (args.ValueKind != JsonValueKind.Object || schema.GetProperty("required").EnumerateArray().Any(k => !args.TryGetProperty(k.GetString()!, out _))) return false;
            foreach (var p in args.EnumerateObject())
            {
                if (!properties.TryGetProperty(p.Name, out var spec)) return false;
                if (spec.GetProperty("type").GetString() == "string")
                {
                    if (p.Value.ValueKind != JsonValueKind.String) return false;
                }
                else if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var n) || n < 1) return false;
            }
            return true;
        }

        // Offsets retain the exact original newline bytes in untouched ranges, including CRLF.
        private static int[] LineStarts(string source)
        {
            var starts = new List<int>();
            if (source.Length > 0) starts.Add(0);
            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
                else if (source[i] is not ('\r' or '\n')) continue;
                if (i + 1 < source.Length) starts.Add(i + 1);
            }
            return starts.ToArray();
        }
        private static string LineText(string source, int[] starts, int index) =>
            source[starts[index]..(index + 1 < starts.Length ? starts[index + 1] : source.Length)].TrimEnd('\r', '\n');

        public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            var args = invocation.Arguments;
            AgentToolResult Result(object value) => new(JsonSerializer.SerializeToElement(value));
            if (!Valid(args)) return Result(new { error = "invalid-arguments" });
            if (state.Submission is not null) return Result(new { error = "source-already-submitted" });
            if (name == "submit_source") return Result(await SubmitSourceAsync(args, invocation.InvocationId, cancellationToken));
            if (name == "apply_edits") return Result(await ApplyAtomicEditsAsync(Path.Combine(state.Work, state.TargetFile), args, state.SyntaxGuard, cancellationToken));
            if (name == "read_file")
            {
                var path = args.GetProperty("path").GetString()!;
                if (state.ReadFirst && (path != state.TargetFile || !state.Reading ||
                    (args.TryGetProperty("start_line", out var page) ? page.GetInt32() : 1) != state.NextPage))
                    return Result(new { error="expected-target-page", path=state.TargetFile, start_line=state.NextPage });
                if (path != state.TargetFile && path != state.ProjectFile && path != "task.md" && !state.SupportFiles.Contains(path, StringComparer.Ordinal)) return Result(new { error = "path-denied" });
                var text = await File.ReadAllTextAsync(Path.Combine(state.Work, path), cancellationToken);
                var starts = LineStarts(text);
                var start = args.TryGetProperty("start_line", out var offset) ? offset.GetInt32() : 1;
                if (start > Math.Max(1, starts.Length)) return Result(new { error = "line-out-of-range", totalLines = starts.Length });
                var lines = Enumerable.Range(start - 1, Math.Min(120, starts.Length - start + 1))
                    .Select(i => new { line = i + 1, text = LineText(text, starts, i) }).ToArray();
                if (state.ReadFirst)
                {
                    var hash = Program.Hash(text);
                    if (state.ReadHash != null && state.ReadHash != hash)
                        throw new InvalidDataException("Source changed during paged read");
                    state.ReadHash = hash;
                    state.NextPage = start + lines.Length <= starts.Length ? start + lines.Length : 0;
                }
                return Result(new { startLine = start, totalLines = starts.Length, sourceHash = Program.Hash(text), content = string.Join("\n", lines.Select(l => $"{l.line}: {l.text}")) });
            }
            if (name is "search_source" or "replace_text" or "replace_lines")
            {
                var path = Path.Combine(state.Work, state.TargetFile);
                var source = await File.ReadAllTextAsync(path, cancellationToken);
                var hash = Program.Hash(source);
                var starts = LineStarts(source);
                if (name == "search_source")
                {
                    var query = args.GetProperty("query").GetString()!;
                    if (query.Length == 0 || query.Contains('\n') || query.Contains('\r')) return Result(new { error = "query-must-be-one-nonempty-line" });
                    var matches = Enumerable.Range(0, starts.Length).Select(i => new { line = i + 1, text = LineText(source, starts, i) })
                        .Where(l => l.text.Contains(query, StringComparison.Ordinal)).ToArray();
                    return Result(new { sourceHash = hash, totalLines = starts.Length, totalMatches = matches.Length, matches = matches.Take(20), truncated = matches.Length > 20 });
                }
                string updated;
                var replacement = args.GetProperty("new_text").GetString()!;
                if (name == "replace_lines")
                {
                    if (args.GetProperty("source_hash").GetString() != hash) return Result(new { error = "stale-source-hash", sourceHash = hash, hint = "Read or search current source before editing." });
                    var first = args.GetProperty("start_line").GetInt32();
                    var last = args.GetProperty("end_line").GetInt32();
                    if (first > last || last > starts.Length) return Result(new { error = "line-out-of-range", totalLines = starts.Length });
                    var end = last < starts.Length ? starts[last] : source.Length;
                    var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : source.Contains('\r') ? "\r" : "\n";
                    replacement = replacement.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline);
                    if (replacement.Length > 0 && !replacement.EndsWith('\n') && !replacement.EndsWith('\r') && (end < source.Length || source.EndsWith('\n') || source.EndsWith('\r'))) replacement += newline;
                    updated = source[..starts[first - 1]] + replacement + source[end..];
                }
                else
                {
                    var oldText = args.GetProperty("old_text").GetString()!;
                    var index = oldText.Length == 0 ? -1 : source.IndexOf(oldText, StringComparison.Ordinal);
                    if (index < 0 || source.IndexOf(oldText, index + 1, StringComparison.Ordinal) >= 0)
                        return Result(new { error = "old-text-must-match-once", sourceHash = hash, hint = "Read/search current source; use numbered replace_lines rather than retyping old comments." });
                    updated = source[..index] + replacement + source[(index + oldText.Length)..];
                }
                if (updated.Length > 64000) return Result(new { error = "source-too-large" });
                if (CheckCandidateSyntax(updated, hash, state.SyntaxGuard, cancellationToken) is { } syntaxError) return Result(syntaxError);
                if (ValidateEditContract(state, updated, args, out var contractReceipt) is { } contractError) return Result(contractError);
                if (await CheckCandidateCompilationAsync(updated, hash, cancellationToken) is { } compileError) return Result(compileError);
                if (state.StageChecks is not null) return Result(await GuardedEditAsync(path, hash, updated, cancellationToken));
                if (state.SyntaxGuard)
                {
                    if (!await CommitSourceAsync(path, hash, updated, cancellationToken)) return Result(new { error = "stale-source-hash", hint = "Source changed before commit; no edits applied." });
                }
                else await File.WriteAllTextAsync(path, updated, cancellationToken);
                await RecordEditContractAsync(state, contractReceipt, cancellationToken);
                if (state.EarlyPublicFeedback) return Result(new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length, compilation = state.LastCandidateCompilation, contractEvidence = state.EditContract, publicFeedback = await EarlyFeedbackAsync(state, cancellationToken) });
            if (state.CompileCandidate is not null) return Result(new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length, compilation = state.LastCandidateCompilation, contractEvidence = state.EditContract });
                if (state.TransactionalContractEvidence) return Result(new { written = true, sourceHash = Program.Hash(updated), contractEvidence = state.EditContract });
                return Result(new { written = true, sourceHash = Program.Hash(updated), totalLines = LineStarts(updated).Length });
            }
            if (name == "build")
            {
                if(++state.Builds>2)return Result(new{error="build-budget"});
                var snapshot=state.DiagnosticContext?await File.ReadAllTextAsync(Path.Combine(state.Work,state.TargetFile),cancellationToken):"";
                var built=await Execution.ProcessAsync(state.Work,["build",state.ProjectFile,"--no-restore","--nologo","-v","quiet"],60,cancellationToken);
                if(state.DiagnosticContext&&built.ExitCode!=0)return Result(new{built.ExitCode,built.Output,diagnosticContext=await DiagnosticContextAsync(state,snapshot,built.Output,cancellationToken)});
                return Result(built);
            }
            if (state.StageChecks is not null)
            {
                var current = Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), cancellationToken));
                if (state.CheckedEdit?.SourceHash != current) return Result(new { error = "no-checked-edit", sourceHash = current });
                return Result(new { sourceHash = current, checks = state.CheckedResults, cached = true, remaining = 2 - state.Verifications });
            }
            if (state.SourceValidationRequired || state.AdaptiveReview) return Result(await ValidateCurrentSourceAsync(state, "verify_examples", cancellationToken));
            if (++state.Verifications > 2) return Result(new { error = "verification-budget" });
            var sourceSnapshot = await File.ReadAllTextAsync(Path.Combine(state.Work, state.TargetFile), cancellationToken);
            var finalHash = Program.Hash(sourceSnapshot);
            var checks = state.VerifyPublic is null ? await VerifyAsync(state.Work, "public", cancellationToken) : await state.VerifyPublic(cancellationToken);
            if (checks.All(x => x.Passed)) state.LastPassHash = finalHash;
            if(state.DiagnosticContext&&checks.Any(c=>c.Name=="build"&&!c.Passed))return Result(new{SourceHash=finalHash,Checks=checks,diagnosticContext=await DiagnosticContextAsync(state,sourceSnapshot,string.Join("\n",checks.Where(c=>c.Name=="build"&&!c.Passed).Select(c=>c.Actual)),cancellationToken)});
            return Result(new { SourceHash = finalHash, Checks = checks });
        }
    }
}
