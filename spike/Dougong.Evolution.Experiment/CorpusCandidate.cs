using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private sealed record CorpusCandidate(string Schema, string ParentSkillHash, string SkillHash, string SkillFile,
        string EvidenceHash, string Model, string Split);

    private const string ValidationCandidateHash = "F845D1963DDC04F0C361A713E6F6D153969A23019E2F6FC4AE6C20F97A0E2462";

    private static void ValidateCorpusSelection(string split, bool model, int repeats, string? candidateHash, bool checkCandidate = true)
    {
        if (split is not ("development" or "validation")) throw new InvalidDataException("Final holdout remains sealed; unknown splits rejected");
        if (split == "validation" && model && (repeats != 2 || checkCandidate && candidateHash != ValidationCandidateHash))
            throw new InvalidDataException("Validation requires exactly two repeats and the frozen second candidate");
    }

    private static string[] CorpusArms(int repeat, bool paired) => !paired ? ["baseline"] : repeat % 2 == 1
        ? ["baseline", "candidate"] : ["candidate", "baseline"];

    private static void ValidateCorpusSkill(string text)
    {
        var (metadata, body) = SkillFrontmatter.Split(text);
        var (parent, _) = SkillFrontmatter.Split(Skill);
        if (metadata.Name != parent.Name || metadata.Description != parent.Description || !metadata.ModelInvocable
            || string.IsNullOrWhiteSpace(body) || Encoding.UTF8.GetByteCount(text) > 8192 || text == Skill
            || Regex.IsMatch(text, @"shell-home|job-retention|ShellCommandPolicy|JobRegistry|named-home|unread-zero|listing-not-consumption", RegexOptions.IgnoreCase))
            throw new InvalidDataException("Candidate must be a distinct generic repository-repair skill with unchanged metadata, no development task identifiers and at most 8192 bytes.");
    }

    private static async Task<string> ReadCorpusCandidateAsync(string path, CancellationToken ct)
    {
        var record = JsonSerializer.Deserialize<CorpusCandidate>(await File.ReadAllTextAsync(path, ct), Program.Json)
            ?? throw new InvalidDataException("Missing candidate");
        var text = await File.ReadAllTextAsync(record.SkillFile, ct);
        ValidateCorpusSkill(text);
        if (record.Schema != "corpus-candidate.v1" || record.ParentSkillHash != Program.Hash(Skill)
            || record.SkillHash != Program.Hash(text) || record.Model != "mimo-v2.6-flash" || record.Split != "development")
            throw new InvalidDataException("Candidate identity/hash mismatch");
        return text;
    }

    internal static async Task<int> ProposeCorpusAsync(string[] reports, CancellationToken ct)
    {
        var evidence = new List<object>();
        string? identity = null;
        foreach (var path in reports)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json"), ct));
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
            var m = manifest.RootElement;
            var r = report.RootElement;
            if (r.GetProperty("Schema").GetString() != "corpus-development-baseline.v2" || !r.GetProperty("Complete").GetBoolean()
                || r.GetProperty("Split").GetString() != "development" || m.GetProperty("SkillHash").GetString() != Program.Hash(Skill)
                || m.GetProperty("Adapter").GetString() != CorpusAdapterVersion
                || r.GetProperty("Trials").GetArrayLength() != r.GetProperty("ExpectedTrials").GetInt32())
                throw new InvalidDataException("Only complete v4 original-skill development reports may propose a candidate");
            string[] fields = ["RunnerHash", "AgentHash", "AiHash", "CatalogSha256", "SystemHash", "WorkflowPolicyHash", "SkillHash", "SyntaxParserHash", "SyntaxCoreHash", "SubmissionPolicy", "Seconds", "Rounds", "ModelCalls", "Builds", "PublicVerifications"];
            var current = string.Join("|", fields.Select(f => m.GetProperty(f).ToString()));
            if (identity is not null && identity != current) throw new InvalidDataException("Development evidence configurations differ");
            identity = current;
            foreach (var trial in r.GetProperty("Trials").EnumerateArray())
            {
                var id = trial.GetProperty("Task").GetString();
                if (id is not ("shell-home" or "job-retention")) throw new InvalidDataException("Non-development evidence rejected");
                var task = m.GetProperty("Tasks").EnumerateArray().Single(t => t.GetProperty("Id").GetString() == id);
                if (task.GetProperty("Split").GetString() != "development") throw new InvalidDataException("Reserved task rejected");
                var scored = trial.GetProperty("Status").GetString() is "passed" or "task-failed";
                using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(trial.GetProperty("Directory").GetString()!, "report.json"), ct));
                var failures = new List<object>();
                if (scored)
                {
                    if (!result.RootElement.GetProperty("SkillLoaded").GetBoolean()) throw new InvalidDataException("Skill not loaded in scored trial");
                    foreach (var check in result.RootElement.GetProperty("Checks").EnumerateArray().Where(c => !c.GetProperty("Passed").GetBoolean()))
                    {
                        // Include development diagnostics only; omit host paths and source implementations.
                        var actual = check.GetProperty("Actual").GetString() ?? "";
                        var diagnostics = Regex.Matches(actual, @"error (CS\d+): ([^\r\n]+)")
                            .Select(x => x.Groups[1].Value + ": " + x.Groups[2].Value.Split(" [/")[0]).Distinct().ToArray();
                        failures.Add(new { Name = check.GetProperty("Name").GetString(), CompilerDiagnostics = diagnostics });
                    }
                }
                evidence.Add(new { Batch = Path.GetFileName(directory), Task = id, Contract = task.GetProperty("Contract").GetString(),
                    Repeat = trial.GetProperty("Repeat").GetInt32(), Status = trial.GetProperty("Status").GetString(), Scored = scored,
                    Outcome = trial.GetProperty("Outcome").GetString(), Failures = failures });
            }
        }
        if (!evidence.Any()) throw new InvalidDataException("No development evidence");
        var error = ChatClientFactory.TryResolve(null, out var providers, out _);
        if (error is not null || providers is null || providers.Selected.Model != "mimo-v2.6-flash"
            || providers.Selected.Protocol != ChatProtocol.AnthropicMessages || providers.Selected.ReasoningEffort is not null)
            throw new ArgumentException("Use Flash / Anthropic / no reasoning_effort");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Dougong.slnx"))) root = root.Parent;
        var dir = Path.Combine(root!.FullName, "artifacts", "evolution", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-corpus-proposal-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var packet = JsonSerializer.Serialize(new { ParentSkill = Skill, Evidence = evidence,
            Interpretation = "All development attempts included. Unsubmitted attempts are unscored. Failures recur at task level, but exact patterns do not repeat; no significance or single Skill defect established.",
            Tools = "Load skill; search_source; numbered read_file including dependencies; apply_edits supports disjoint inclusive ranges in one original hash snapshot, atomic validation and syntax guard; build and verify_examples each at most twice; submit_source alone freezes final source. Total 12 calls/rounds, 180 seconds, 8192 output tokens. Syntax validity is not type or behavior validity." }, Program.Json);
        await File.WriteAllTextAsync(Path.Combine(dir, "evidence.json"), packet, ct);
        var prompt = "Generate exactly ONE improved generic reusable SKILL.md using ONLY the supplied development packet. Return only the complete file. Keep the original name AND description exactly unchanged. No task identifiers, file names, concrete patches, test answers, hardcoded examples, new permissions or guarantees. Under 8192 UTF-8 bytes. Preserve minimal general repairs and bounded resource contracts. Address type/member/call-site consistency, state invariants and consumption semantics, complete hash-bound edits, diagnostic-driven verification and explicit timely submission. Do not infer behavioral success from compilation. The skill must guide a general workflow, not describe these two solutions.\n" + packet;
        var config = providers.Selected;
        var ledger = new UsageLedger();
        using var http = new HttpClient(new TransportTraceHandler(dir, new SocketsHttpHandler(), "disabled")) { Timeout = TimeSpan.FromMinutes(5) };
        using var client = new RecordingClient(new UsageRecordingChatClient(ChatClientFactory.Create(config, http), ledger, "corpus-proposal", config.Name, config.Model, config.Protocol), dir);
        Console.WriteLine("CORPUS PROPOSAL: " + dir);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], cancellationToken: ct);
        var text = response.Text.Trim();
        await File.WriteAllTextAsync(Path.Combine(dir, "response.txt"), text, ct);
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal)) text = text[(text.IndexOf('\n') + 1)..^3].Trim();
        ValidateCorpusSkill(text);
        var file = Path.Combine(dir, "SKILL.md");
        await File.WriteAllTextAsync(file, text, new UTF8Encoding(false), ct);
        await SaveAsync(dir, "candidate.json", new CorpusCandidate("corpus-candidate.v1", Program.Hash(Skill), Program.Hash(text), file, Program.Hash(packet), config.Model, "development"), ct);
        await SaveAsync(dir, "usage.json", ledger.Records.ToArray(), ct);
        await SaveAsync(dir, "provenance.json", new { Reports = reports.Select(Path.GetFullPath).ToArray(), EvidenceHash = Program.Hash(packet), CandidateHash = Program.Hash(text), GeneratedAt = DateTimeOffset.UtcNow, Requests = 1, Activation = false }, ct);
        Console.WriteLine("CANDIDATE: " + Path.Combine(dir, "candidate.json"));
        return 0;
    }

    internal static async Task<int> CheckCorpusPairAsync(CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "dougong-pair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var text = Skill + "\nCheck declared types and callers before editing.";
        var file = Path.Combine(work, "SKILL.md");
        await File.WriteAllTextAsync(file, text, ct);
        await SaveAsync(work, "candidate.json", new CorpusCandidate("corpus-candidate.v1", Program.Hash(Skill), Program.Hash(text), file, "test", "mimo-v2.6-flash", "development"), ct);
        var checks = new List<bool> { await ReadCorpusCandidateAsync(Path.Combine(work, "candidate.json"), ct) == text,
            CorpusArms(1, true).SequenceEqual(new[] { "baseline", "candidate" }), CorpusArms(2, true).SequenceEqual(new[] { "candidate", "baseline" }),
            CorpusArms(1, false).SequenceEqual(new[] { "baseline" }) };
        foreach (var invalid in new[] { text.Replace("name: repository-repair", "name: other"), text.Replace("preserving its existing contracts", "altering contracts"), text + " JobRegistry", text + new string('x', 8192), Skill })
        { try { ValidateCorpusSkill(invalid); checks.Add(false); } catch (InvalidDataException) { checks.Add(true); } }
        await File.WriteAllTextAsync(file, text + "\nmutated", ct);
        try { await ReadCorpusCandidateAsync(Path.Combine(work, "candidate.json"), ct); checks.Add(false); } catch (InvalidDataException) { checks.Add(true); }
        foreach (var split in new[] { "final-holdout", "holdout", "unknown" })
        { try { ValidateCorpusSelection(split, true, 2, ValidationCandidateHash); checks.Add(false); } catch (InvalidDataException) { checks.Add(true); } }
        foreach (var input in new[] { (1, ValidationCandidateHash), (3, ValidationCandidateHash), (2, (string?)null), (2, Program.Hash(text)) })
        { try { ValidateCorpusSelection("validation", true, input.Item1, input.Item2); checks.Add(false); } catch (InvalidDataException) { checks.Add(true); } }
        ValidateCorpusSelection("validation", true, 2, ValidationCandidateHash); checks.Add(true);
        ValidateCorpusSelection("development", true, 2, Program.Hash(text)); checks.Add(true);
        Directory.Delete(work, true);
        Console.WriteLine($"CORPUS PAIR CHECK: {checks.Count(x => x)}/{checks.Count}");
        return checks.All(x => x) ? 0 : 2;
    }
}
