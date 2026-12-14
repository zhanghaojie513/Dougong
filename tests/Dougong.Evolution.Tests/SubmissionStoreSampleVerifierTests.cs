using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class SubmissionStoreSampleVerifierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "store-sample-tests-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public async Task A_real_committed_journal_is_required_and_stale_source_or_partial_receipt_cannot_qualify()
    {
        Directory.CreateDirectory(_root);
        await using var store = await JsonlAgentStore.OpenAsync(Path.Combine(_root, "session.jsonl"), "session");
        const string source = "class Current {}"; var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        await store.CommitAsync(new(0, StoreRecordKind.UserInput, JsonSerializer.SerializeToElement("host task")));
        await store.CommitAsync(new(0, StoreRecordKind.ModelResponse, JsonSerializer.SerializeToElement(new
        { calls = new[] { new { id = "submit", tool = "submit_source", arguments = new { source_hash = hash } } } })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallStarted, JsonSerializer.SerializeToElement(new
        { id = "submit", tool = "submit_source", arguments = JsonSerializer.Serialize(new { source_hash = hash }) })));
        await store.CommitAsync(new(0, StoreRecordKind.ToolCallCompleted, JsonSerializer.SerializeToElement(new
        { id = "submit", tool = "submit_source", outcome = "Succeeded", content = JsonSerializer.Serialize(new { submitted = true, sourceHash = hash }) })));
        var observation = new HarnessLiveObservation(Guid.NewGuid().ToString("N"), "session", "turn", "config", null, true, false, 100,
            [new(1, "tool_calls", true, 10, 10, 20, "stream", 100)]);
        var proof = new HarnessSubmissionStoreProof(store, 1, 4, source, "family", HarnessSamplePartition.Development,
            new(false, false, true, hash, 1, 12, 0, 100, 10),
            new(true, true, [new("task", true, "independent-host-check")], new(1, 100, new(20, null, "PLAN")), "host", "host"), true);
        HarnessSubmissionStoreProof? current = proof;
        var verifier = new SubmissionStoreSampleVerifier((o, ct) => Task.FromResult<HarnessSubmissionStoreProof?>(current));
        Assert.NotNull(await verifier.VerifyAsync(observation, default));
        Assert.NotNull(await verifier.VerifyAsync(observation with { EnumerationCompleted = false }, default));
        current = proof with { SourceText = "class Mutated {}" }; Assert.Null(await verifier.VerifyAsync(observation, default));
        current = proof with { LastSequence = 3 }; Assert.Null(await verifier.VerifyAsync(observation, default));
        current = proof with { ProviderUsageVerified = false }; Assert.Null(await verifier.VerifyAsync(observation, default));
        current = proof with { Checkpoint = proof.Checkpoint with { Submitted = false } }; Assert.Null(await verifier.VerifyAsync(observation, default));
        current = proof; Assert.Null(await verifier.VerifyAsync(observation with { SessionId = "another-session" }, default));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
