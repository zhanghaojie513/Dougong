using System.Text.Json;
using Dougong.Evolution;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static async Task<HarnessOptimizationProposal> LoadFrozenCandidateSeedAsync(string repo, string directory, HarnessBundle original, CancellationToken ct)
    {
        var source = Path.Combine(repo, "artifacts", "auto-harness-real", "batch-v6", "20261210-075945-run-e03c52ec");
        var destination = Path.Combine(directory, "seed-proposal"); Directory.CreateDirectory(destination);
        var hashes = new Dictionary<string, string>();
        foreach (var file in new[] { "plan.json", "candidate-compliance.json", "optimizer/evidence-inventory.json", "optimizer/evidence-bindings.json", "optimizer/parsed-proposal.json", "optimizer/response.txt", "optimizer/request-01.json", "optimizer/transport-01.json" })
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(source, file), ct); hashes[file] = ByteHash(bytes);
            var copy = Path.Combine(destination, file); Directory.CreateDirectory(Path.GetDirectoryName(copy)!); await File.WriteAllBytesAsync(copy, bytes, ct);
        }
        var inventory = JsonSerializer.Deserialize<DevelopmentEvidenceReference[]>(await File.ReadAllTextAsync(Path.Combine(destination, "optimizer/evidence-inventory.json"), ct), Program.Json)!;
        var choice = JsonSerializer.Deserialize<ReferencedStructuralChoice>(await File.ReadAllTextAsync(Path.Combine(destination, "optimizer/response.txt"), ct), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        ValidateEvidenceRoles(choice, inventory);
        foreach (var entry in inventory) if (ByteHash(await File.ReadAllBytesAsync(entry.SourcePath, ct)) != entry.SourceSha256) throw new InvalidDataException("Seed evidence changed");
        var proposal = JsonSerializer.Deserialize<HarnessOptimizationProposal>(await File.ReadAllTextAsync(Path.Combine(destination, "optimizer/parsed-proposal.json"), ct), Program.Json)!;
        var failed = inventory.Where(e => choice.FailedEvidenceIds.Contains(e.Id)).Select(e => e.TaskId).Distinct().ToArray();
        if (proposal.Hypothesis != choice.Hypothesis || !failed.SequenceEqual(proposal.SourceTaskIds) || proposal.Bundle.Name != original.Name
            || proposal.Bundle.Assets.Count != original.Assets.Count
            || !proposal.Bundle.Assets.Where(a => a.Kind is HarnessAssetKind.SystemPrompt or HarnessAssetKind.ContextPolicy).OrderBy(a => a.Kind)
                .SequenceEqual(original.Assets.Where(a => a.Kind is HarnessAssetKind.SystemPrompt or HarnessAssetKind.ContextPolicy).OrderBy(a => a.Kind))
            || proposal.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.ToolPolicy).Target != CompactContractProfile
            || proposal.Bundle.Assets.Single(a => a.Kind == HarnessAssetKind.ToolPolicy).Content != original.Assets.Single(a => a.Kind == HarnessAssetKind.ToolPolicy).Content)
            throw new InvalidDataException("Seed proposal is not the exact grounded frozen profile");
        await SaveAsync(directory, "seed-provenance.json", new { Source = source, SourceHashes = hashes, NewGenerationCalls = 0, NewGenerationTokens = 0,
            HistoricalGenerationTokens = proposal.Usage.Tokens, Rule = "Reuse immutable compliant v6 model proposal; do not copy old task scores or charge historical usage as a new call" }, ct);
        return proposal with { Usage = new(0, null, "PLAN") };
    }
}
