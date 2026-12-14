using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dougong.Agent;
using Dougong.Evolution;

namespace Dougong.Evolution.Tests;

public sealed class SkillVersionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dougong-evolution-tests-" + Guid.NewGuid().ToString("N"));
    private SkillVersionStore Store => new(_root);
    private static string Skill(string body, bool hidden = false) => "---\nname: repair\ndescription: Repair project contracts.\n"
        + (hidden ? "disable-model-invocation: true\n" : "") + "---\n" + body + "\n";
    private string Blob(SkillVersion version) => Path.Combine(_root, "versions", version.Name, version.ContentHash, "SKILL.md");

    [Fact]
    public async Task Import_is_exact_idempotent_and_never_activates()
    {
        var text = Skill("Read the contract.").Replace("\n", "\r\n", StringComparison.Ordinal);
        var store = Store;
        var a = await store.ImportAsync(text);
        var b = await new SkillVersionStore(_root).ImportAsync(text);
        Assert.Equal(a, b);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), a.ContentHash);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), a.ByteLength);
        Assert.Equal(text, await store.ReadMarkdownAsync(a));
        Assert.Null(await store.GetActiveAsync("repair"));
        Assert.Single(await store.ListVersionsAsync("repair"));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "staging")));
    }

    [Fact]
    public async Task Activation_rollback_and_session_reopen_are_version_bound()
    {
        var store = Store;
        var a = await store.ImportAsync(Skill("Version A"));
        var b = await store.ImportAsync(Skill("Version B"));
        var first = await store.ActivateAsync(a, 0, "Approve A");
        var sessionA = await store.BindSessionAsync("stable/session A", "repair");
        var second = await store.ActivateAsync(b, first.Revision, "Approve B");
        var sessionB = await store.BindSessionAsync("stable/session B", "repair");
        var rolledBack = await store.RollbackAsync("repair", second.Revision, "Rollback B");
        Assert.Equal(3, rolledBack.Revision);
        Assert.Equal(a, rolledBack.Version);
        Assert.Equal(b, rolledBack.PreviousVersion);
        Assert.Equal(a, (await store.BindSessionAsync("new session", "repair")).Binding.Version);
        var reopenedB = await new SkillVersionStore(_root).BindSessionAsync("stable/session B", "repair");
        Assert.Equal(sessionB.Binding, reopenedB.Binding);
        Assert.Equal(b, reopenedB.Binding.Version);
        Assert.Equal(2, reopenedB.Binding.ActivationRevision);
        Assert.Contains("Version B", await Load(reopenedB));
        Assert.Contains("Version A", await Load(sessionA));
        Assert.Equal(4, (await store.RollbackAsync("repair", 3, "Undo rollback")).Revision);
        Assert.Equal(b, (await store.GetActiveAsync("repair"))!.Version);
    }

    [Fact]
    public async Task Stale_revisions_cannot_overwrite_activation_even_after_an_ABA_cycle()
    {
        var store = Store;
        var a = await store.ImportAsync(Skill("A"));
        var b = await store.ImportAsync(Skill("B"));
        await store.ActivateAsync(a, 0, "A");
        await store.ActivateAsync(b, 1, "B");
        await store.RollbackAsync("repair", 2, "A again");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ActivateAsync(b, 1, "Stale"));
        Assert.Equal(3, (await store.GetActiveAsync("repair"))!.Revision);
        Assert.Equal(3, (await store.ActivateAsync(a, 3, "Idempotent")).Revision);
    }

    [Fact]
    public async Task Two_store_instances_use_compare_and_swap()
    {
        var a = await Store.ImportAsync(Skill("A"));
        var b = await Store.ImportAsync(Skill("B"));
        async Task<bool> Try(SkillVersion version)
        {
            try { await new SkillVersionStore(_root).ActivateAsync(version, 0, "Concurrent approval"); return true; }
            catch (InvalidOperationException) { return false; }
        }
        var results = await Task.WhenAll(Try(a), Try(b));
        Assert.Equal(1, results.Count(x => x));
        var current = await Store.GetActiveAsync("repair");
        Assert.Equal(1, current!.Revision);
        Assert.Contains(current.Version, new[] { a, b });
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "active"), "*.tmp-*"));
    }

    [Fact]
    public async Task Concurrent_identical_imports_publish_one_complete_version()
    {
        var versions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new SkillVersionStore(_root).ImportAsync(Skill("Same"))));
        Assert.All(versions, v => Assert.Equal(versions[0], v));
        Assert.Single(await Store.ListVersionsAsync("repair"));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "staging")));
    }

    [Fact]
    public async Task Tampered_snapshot_fails_reads_activation_and_resume_but_cannot_mutate_a_live_binding()
    {
        var store = Store;
        var version = await store.ImportAsync(Skill("Verified original"));
        await store.ActivateAsync(version, 0, "Approved");
        var pinned = await store.BindSessionAsync("existing", "repair");
        await File.WriteAllTextAsync(Blob(version), Skill("Tampered version"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadMarkdownAsync(version));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ActivateAsync(version, 1, "Try corrupt"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.BindSessionAsync("existing", "repair"));
        Assert.Contains("Verified original", await Load(pinned));
        Assert.DoesNotContain("Tampered", await Load(pinned));
    }

    [Fact]
    public async Task Corrupt_rollback_target_does_not_change_active_pointer()
    {
        var store = Store;
        var a = await store.ImportAsync(Skill("A"));
        var b = await store.ImportAsync(Skill("B"));
        await store.ActivateAsync(a, 0, "A");
        await store.ActivateAsync(b, 1, "B");
        await File.WriteAllTextAsync(Blob(a), "corrupt");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.RollbackAsync("repair", 2, "Bad rollback"));
        Assert.Equal(b, (await store.GetActiveAsync("repair"))!.Version);
        Assert.Equal(2, (await store.GetActiveAsync("repair"))!.Revision);
    }

    [Fact]
    public async Task Corrupt_manifest_and_active_json_fail_closed()
    {
        var store = Store;
        var version = await store.ImportAsync(Skill("A"));
        await store.ActivateAsync(version, 0, "A");
        var manifest = Path.Combine(Path.GetDirectoryName(Blob(version))!, "manifest.json");
        await File.WriteAllTextAsync(manifest, "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadMarkdownAsync(version));
        await File.WriteAllTextAsync(Path.Combine(_root, "active", "repair.json"), "not json");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetActiveAsync("repair"));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("bad/name")]
    [InlineData("repair\n")]
    [InlineData("con")]
    [InlineData("lpt1")]
    public async Task Invalid_names_do_not_enter_storage_paths(string name)
    {
        var store = Store;
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetActiveAsync(name));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ReadMarkdownAsync(new(name, new string('A', 64), 1)));
    }

    [Fact]
    public async Task Import_rejects_missing_metadata_and_oversize_without_publication()
    {
        var store = Store;
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync("body only"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ImportAsync(Skill(new string('x', SkillVersionStore.MaximumSkillBytes))));
        var file = Path.Combine(_root, "oversize.md");
        await File.WriteAllTextAsync(file, new string('x', SkillVersionStore.MaximumSkillBytes + 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportFileAsync(file));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "versions")));
    }

    [Fact]
    public async Task Missing_activation_and_rollback_do_not_silently_select_any_version()
    {
        var store = Store;
        var a = await store.ImportAsync(Skill("A"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.BindSessionAsync("new", "repair"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RollbackAsync("repair", 0, "Missing"));
        await store.ActivateAsync(a, 0, "A");
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RollbackAsync("repair", 1, "No prior version"));
        Assert.Equal(1, (await store.GetActiveAsync("repair"))!.Revision);
    }

    [Fact]
    public async Task Hidden_skill_is_neither_catalogued_nor_loaded()
    {
        var store = Store;
        var version = await store.ImportAsync(Skill("Hidden body", hidden: true));
        await store.ActivateAsync(version, 0, "Explicit hidden skill");
        var session = await store.BindSessionAsync("hidden", "repair");
        Assert.DoesNotContain("- repair", session.CatalogText);
        var dispatcher = new ToolDispatcher(new Approver(), workspace: _root);
        dispatcher.Register(session.CreateTool());
        var result = await dispatcher.DispatchAsync(new("load", "skill", JsonSerializer.SerializeToElement(new { name = "repair" })));
        Assert.False(result.Result!.Content.GetProperty("ok").GetBoolean());
        Assert.Null(result.Result.Content.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Waiting_for_another_writer_can_be_cancelled_without_a_pointer_change()
    {
        var store = Store;
        var version = await store.ImportAsync(Skill("A"));
        using var held = new FileStream(Path.Combine(_root, "locks", "repair.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ActivateAsync(version, 0, "Cancelled", stop.Token));
        Assert.Null(await store.GetActiveAsync("repair"));
    }

    [Fact]
    public async Task Two_process_writers_cannot_both_commit_the_same_revision()
    {
        _ = Store;
        var inputA = Path.Combine(_root, "a.md"); var inputB = Path.Combine(_root, "b.md");
        await File.WriteAllTextAsync(inputA, Skill("A")); await File.WriteAllTextAsync(inputB, Skill("B"));
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var sample = Path.Combine(repo, "samples", "evolution-manual", "bin", configuration, "net11.0", "evolution-manual.dll");
        async Task<(int Code, string Output)> Worker(string input)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var value in new[] { sample, "--try-activate", _root, input, "0" }) start.ArgumentList.Add(value);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(stop.Token); }
            catch { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); throw; }
            return (process.ExitCode, await output + await error);
        }
        var results = await Task.WhenAll(Worker(inputA), Worker(inputB));
        Assert.True(results.Count(r => r.Code == 0) == 1 && results.Count(r => r.Code == 3) == 1, string.Join("\n", results.Select(r => r.Output)));
        Assert.Equal(1, (await Store.GetActiveAsync("repair"))!.Revision);
    }

    [Fact]
    public async Task Utf8_BOM_is_preserved_in_identity_but_not_in_parsed_metadata()
    {
        var store = Store;
        var text = "\uFEFF" + Skill("BOM body").Replace("\n", "\r\n", StringComparison.Ordinal);
        var file = Path.Combine(_root, "bom.md");
        await File.WriteAllBytesAsync(file, Encoding.UTF8.GetBytes(text));
        var version = await store.ImportFileAsync(file);
        Assert.Equal(text, await store.ReadMarkdownAsync(version));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), version.ContentHash);
        await store.ActivateAsync(version, 0, "BOM imported");
        Assert.Contains("BOM body", await Load(await store.BindSessionAsync("bom", "repair")));
    }

    [Fact]
    public async Task Readers_never_observe_a_partial_activation_during_repeated_writes()
    {
        var store = Store;
        var a = await store.ImportAsync(Skill("A"));
        var b = await store.ImportAsync(Skill("B"));
        await store.ActivateAsync(a, 0, "Initial");
        async Task Write()
        {
            for (int i = 1; i <= 24; i++)
                await new SkillVersionStore(_root).ActivateAsync(i % 2 == 1 ? b : a, i, "Atomic switch");
        }
        var writer = Write();
        int reads = 0;
        do
        {
            var current = await new SkillVersionStore(_root).GetActiveAsync("repair");
            Assert.NotNull(current);
            Assert.Contains(current.Version, new[] { a, b });
            reads++;
        } while (!writer.IsCompleted);
        await writer;
        Assert.True(reads > 0);
        Assert.Equal(25, (await store.GetActiveAsync("repair"))!.Revision);
    }

    private async Task<string> Load(PinnedSkillSession session)
    {
        var dispatcher = new ToolDispatcher(new Approver(), workspace: _root);
        dispatcher.Register(session.CreateTool());
        var loaded = await dispatcher.DispatchAsync(new(Guid.NewGuid().ToString("N"), "skill", JsonSerializer.SerializeToElement(new { name = "repair" })));
        Assert.Equal(ToolCallOutcome.Succeeded, loaded.Outcome);
        Assert.Equal(session.Binding.Version.ContentHash, loaded.Result!.Content.GetProperty("versionHash").GetString());
        Assert.DoesNotContain(_root, session.CatalogText);
        return loaded.Result.Content.GetProperty("content").GetString()!;
    }
    private sealed class Approver : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(ToolApprovalDecision.Allow("Test registered pinned reader"));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
}
