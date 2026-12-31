using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>Content-addressed whole-bundle snapshots, atomic CAS activation, rollback and durable session binding.</summary>
public sealed class HarnessBundleStore
{
    private readonly string _root;
    public HarnessBundleStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root); _root = Path.GetFullPath(root);
        foreach (var d in new[] { "versions", "active", "sessions", "locks", "staging", "runs", "evaluations" }) Directory.CreateDirectory(Path.Combine(_root, d));
    }
    /// <summary>Import a verified AutoHarness ZIP without activating it. Supply the hash from a trusted delivery receipt.</summary>
    public async Task<HarnessBundleVersion> ImportPackageAsync(string path, string expectedHash, CancellationToken ct = default)
    {
        var bytes = await HarnessFiles.ReadBounded(path, 2 * 1024 * 1024, ct);
        if (HarnessFiles.Hash(bytes) != expectedHash) throw new InvalidDataException("Package digest mismatch.");
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (archive.Entries.Count != 3) throw new InvalidDataException("Unexpected package entries.");
        T Read<T>(string name)
        {
            var entry = archive.GetEntry(name) ?? throw new InvalidDataException("Missing " + name);
            if (entry.Length is < 1 or > 1048576) throw new InvalidDataException("Invalid entry size.");
            using var stream = entry.Open();
            var payload = new byte[entry.Length];
            stream.ReadExactly(payload);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected entry length.");
            return JsonSerializer.Deserialize<T>(payload, HarnessBundleRules.Json) ?? throw new InvalidDataException(name);
        }
        var manifest = Read<PackageManifest>("manifest.json");
        var result = Read<HarnessEvolutionResult>("evaluation.json");
        var bundle = HarnessBundleRules.Freeze(Read<HarnessBundle>("bundle.json"));
        var canonical = JsonSerializer.SerializeToUtf8Bytes(bundle, HarnessBundleRules.Json);
        var version = new HarnessBundleVersion(bundle.Name, HarnessFiles.Hash(canonical), canonical.Length);
        if (manifest.Version != version || result.Candidate != version || result.Original != manifest.Original ||
            result.RunId != manifest.RunId || result.Outcome != HarnessEvolutionOutcome.ValidatedCandidate)
            throw new InvalidDataException("Package evaluation mismatch.");
        return await ImportAsync(bundle, ct);
    }

    private sealed record PackageManifest(HarnessBundleVersion Version, HarnessBundleVersion Original, string RunId);

    public async Task<HarnessBundleVersion> ImportAsync(HarnessBundle bundle, CancellationToken ct = default)
    {
        bundle = HarnessBundleRules.Freeze(bundle);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(bundle, HarnessBundleRules.Json);
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException("Bundle exceeds 1 MiB.");
        var version = new HarnessBundleVersion(bundle.Name, HarnessFiles.Hash(bytes), bytes.Length);
        var dest = VersionPath(version);
        if (File.Exists(Path.Combine(dest, "bundle.json"))) { _ = await ReadAsync(version, ct); return version; }
        var stage = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        try
        {
            await HarnessFiles.WriteNew(Path.Combine(stage, "bundle.json"), bytes, ct);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!); ct.ThrowIfCancellationRequested();
            try { Directory.Move(stage, dest); } catch (IOException) when (Directory.Exists(dest)) { _ = await ReadAsync(version, ct); }
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        return version;
    }
    public async Task<HarnessBundle> ReadAsync(HarnessBundleVersion version, CancellationToken ct = default)
    {
        Validate(version);
        var bytes = await HarnessFiles.ReadBounded(Path.Combine(VersionPath(version), "bundle.json"), 1024 * 1024, ct);
        if (bytes.Length != version.ByteLength || HarnessFiles.Hash(bytes) != version.ContentHash) throw new InvalidDataException("Bundle hash/length mismatch.");
        var bundle = HarnessBundleRules.Freeze(JsonSerializer.Deserialize<HarnessBundle>(bytes, HarnessBundleRules.Json) ?? throw new InvalidDataException("Missing bundle."));
        if (bundle.Name != version.Name) throw new InvalidDataException("Bundle identity mismatch.");
        return bundle;
    }
    public async Task<IReadOnlyList<HarnessBundleVersion>> ListVersionsAsync(string name, CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(name); var root = Path.Combine(_root, "versions", name);
        if (!Directory.Exists(root)) return Array.Empty<HarnessBundleVersion>();
        var versions = new List<HarnessBundleVersion>();
        foreach (var path in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            var bytes = await HarnessFiles.ReadBounded(Path.Combine(path, "bundle.json"), 1024 * 1024, ct);
            var version = new HarnessBundleVersion(name, Path.GetFileName(path), bytes.Length);
            _ = await ReadAsync(version, ct); versions.Add(version);
        }
        return versions.AsReadOnly();
    }
    public async Task<HarnessBundleActivation?> GetActiveAsync(string name, CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(name);
        var path = Path.Combine(_root, "active", name + ".json");
        byte[] bytes; try { bytes = await HarnessFiles.ReadBounded(path, 16384, ct); } catch (FileNotFoundException) { return null; }
        var value = JsonSerializer.Deserialize<HarnessBundleActivation>(bytes, HarnessBundleRules.Json) ?? throw new InvalidDataException("Missing activation.");
        if (value.Revision < 1 || value.Version is null || value.Version.Name != name || string.IsNullOrWhiteSpace(value.Reason) || value.ChangedAt == default
            || value.PreviousVersion is not null && value.PreviousVersion.Name != name) throw new InvalidDataException("Invalid activation.");
        _ = await ReadAsync(value.Version, ct); return value;
    }
    public async Task<HarnessBundleActivation> ActivateAsync(HarnessBundleVersion version, long expectedRevision, string reason, CancellationToken ct = default)
    {
        Validate(version); Change(expectedRevision, reason);
        using var lease = await HarnessFiles.Lock(Path.Combine(_root, "locks", version.Name), ct);
        var active = await GetActiveAsync(version.Name, ct);
        if ((active?.Revision ?? 0) != expectedRevision) throw new InvalidOperationException("Bundle activation revision changed.");
        _ = await ReadAsync(version, ct);
        if (active?.Version == version) return active;
        var next = new HarnessBundleActivation(checked(expectedRevision + 1), version, active?.Version, reason, DateTimeOffset.UtcNow);
        await HarnessFiles.Publish(Path.Combine(_root, "active", version.Name + ".json"), next, ct); return next;
    }
    public async Task<HarnessBundleActivation> RollbackAsync(string name, long expectedRevision, string reason, CancellationToken ct = default)
    {
        HarnessBundleRules.CheckName(name); Change(expectedRevision, reason);
        using var lease = await HarnessFiles.Lock(Path.Combine(_root, "locks", name), ct);
        var active = await GetActiveAsync(name, ct) ?? throw new InvalidOperationException("No active bundle.");
        if (active.Revision != expectedRevision) throw new InvalidOperationException("Bundle activation revision changed.");
        var previous = active.PreviousVersion ?? throw new InvalidOperationException("No rollback target.");
        _ = await ReadAsync(previous, ct);
        var next = new HarnessBundleActivation(checked(expectedRevision + 1), previous, active.Version, reason, DateTimeOffset.UtcNow);
        await HarnessFiles.Publish(Path.Combine(_root, "active", name + ".json"), next, ct); return next;
    }
    /// <summary>Look up a serving session without creating a new binding for a late event.</summary>
    public async Task<HarnessBundleBinding?> FindBindingAsync(string sessionId,string name,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        HarnessBundleRules.CheckName(name);
        var path=Path.Combine(_root,"sessions",HarnessFiles.Hash(Encoding.UTF8.GetBytes(sessionId)),name+".json");
        if (!File.Exists(path)) return null;
        var binding=JsonSerializer.Deserialize<HarnessBundleBinding>(await HarnessFiles.ReadBounded(path,8192,ct),HarnessBundleRules.Json);
        if (binding?.SessionId!=sessionId || binding.Version?.Name!=name || binding.ActivationRevision<1)
            throw new InvalidDataException("Binding mismatch.");
        return binding;
    }
    public async Task<PinnedHarnessSession> BindSessionAsync(string sessionId, string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId); HarnessBundleRules.CheckName(name);
        if (sessionId.Length > 256) throw new ArgumentException("Session ID too long.");
        using var lease = await HarnessFiles.Lock(Path.Combine(_root, "locks", name), ct);
        var path = Path.Combine(_root, "sessions", HarnessFiles.Hash(Encoding.UTF8.GetBytes(sessionId)), name + ".json");
        HarnessBundleBinding binding;
        if (File.Exists(path))
            binding = JsonSerializer.Deserialize<HarnessBundleBinding>(await HarnessFiles.ReadBounded(path, 8192, ct), HarnessBundleRules.Json) ?? throw new InvalidDataException("Missing binding.");
        else
        {
            var active = await GetActiveAsync(name, ct) ?? throw new InvalidOperationException("No active bundle.");
            binding = new(sessionId, active.Version, active.Revision);
        }
        if (binding.SessionId != sessionId || binding.Version is null || binding.Version.Name != name || binding.ActivationRevision < 1) throw new InvalidDataException("Binding mismatch.");
        var bundle = await ReadAsync(binding.Version, ct);
        if (!File.Exists(path)) await HarnessFiles.Publish(path, binding, ct);
        return new(binding, bundle);
    }
    internal string MonitorDirectory(string name) =>
        Directory.CreateDirectory(Path.Combine(_root, "monitor", name)).FullName;

    internal string NewRun()
    {
        var id = Guid.NewGuid().ToString("N"); Directory.CreateDirectory(Path.Combine(_root, "runs", id)); return id;
    }
    internal Task Journal(string id, object value) => HarnessFiles.Publish(Path.Combine(_root, "runs", id, "journal.json"), value, CancellationToken.None);
    /// <summary>Read bounded recorded evaluation evidence for host delivery/review; never reruns tasks or consumes validation.</summary>
    public Task<JsonElement> ReadRunJournalAsync(string runId, CancellationToken cancellationToken = default) => ReadJournal(runId, cancellationToken);
    internal async Task<JsonElement> ReadJournal(string id, CancellationToken ct)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid run identity.");
        using var journal = JsonDocument.Parse(await HarnessFiles.ReadBounded(Path.Combine(_root, "runs", id, "journal.json"), 32 * 1024 * 1024, ct));
        return journal.RootElement.Clone();
    }
    private string ValidationPath(string name, string setId) => Path.Combine(_root, "evaluations", HarnessFiles.Hash(Encoding.UTF8.GetBytes(name + "\n" + setId)) + ".json");
    private string EvidenceClaimsPath => Path.Combine(_root, "evaluations", "evidence-claims.json");
    private async Task<Dictionary<string, string>> ReadEvidenceClaims(CancellationToken ct)
    {
        if (!File.Exists(EvidenceClaimsPath)) return new(StringComparer.Ordinal);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(await HarnessFiles.ReadBounded(EvidenceClaimsPath, 32 * 1024 * 1024, ct), HarnessBundleRules.Json)
            ?? throw new InvalidDataException("Missing evidence claims.");
    }
    internal async Task<bool> ValidationUsed(string name, string setId, IReadOnlyList<string>? evidenceIds, CancellationToken ct)
    {
        if (File.Exists(ValidationPath(name, setId))) return true;
        if (evidenceIds is not { Count: > 0 }) return false;
        var claims = await ReadEvidenceClaims(ct);
        return evidenceIds.Any(claims.ContainsKey);
    }
    internal async Task<bool> ClaimValidation(string name, string setId, string run, IReadOnlyList<string>? evidenceIds, CancellationToken ct)
    {
        // One store-wide lock and one atomic registry publication claim all evidence together.
        // Publish before the set marker: interruption may burn a holdout, never make it reusable.
        using var lease = await HarnessFiles.Lock(Path.Combine(_root, "locks", "validation-evidence"), ct);
        if (await ValidationUsed(name, setId, evidenceIds, ct)) return false;
        if (evidenceIds is { Count: > 0 })
        {
            var claims = await ReadEvidenceClaims(ct);
            foreach (var evidence in evidenceIds) claims.Add(evidence, run);
            await HarnessFiles.Publish(EvidenceClaimsPath, claims, ct);
        }
        await HarnessFiles.WriteNew(ValidationPath(name, setId), JsonSerializer.SerializeToUtf8Bytes(new { run, setId }), ct);
        return true;
    }
    private string VersionPath(HarnessBundleVersion v) => Path.Combine(_root, "versions", v.Name, v.ContentHash);
    private static void Validate(HarnessBundleVersion v)
    {
        ArgumentNullException.ThrowIfNull(v); HarnessBundleRules.CheckName(v.Name);
        if (v.ContentHash is null || v.ContentHash.Length != 64 || v.ContentHash.Any(c => !char.IsAsciiHexDigitUpper(c)) || v.ByteLength is < 1 or > 1024 * 1024)
            throw new InvalidDataException("Invalid bundle version.");
    }
    private static void Change(long revision, string reason)
    {
        if (revision < 0 || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new ArgumentException("Invalid activation request.");
    }
}

internal static class HarnessFiles
{
    internal static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value));
    internal static async Task WriteNew(string path, byte[] bytes, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, ct); await stream.FlushAsync(ct); stream.Flush(true);
    }
    internal static async Task Publish<T>(string path, T value, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try { await WriteNew(temp, JsonSerializer.SerializeToUtf8Bytes(value, HarnessBundleRules.Json), ct); ct.ThrowIfCancellationRequested(); await MovePublishedAsync(temp, path, true, ct); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static async Task MovePublishedAsync(string temporary, string path, bool overwrite, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { File.Move(temporary, path, overwrite); return; }
            catch (Exception ex) when (OperatingSystem.IsWindows() && overwrite &&
                ex is IOException or UnauthorizedAccessException && (ex.HResult & 0xffff) is 5 or 32 or 33 &&
                clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                // A scanner or reader may briefly deny Windows replacement. Keep the old complete file.
                await Task.Delay(20, ct);
            }
        }
    }
    internal static async Task<byte[]> ReadBounded(string path, int maximum, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var bytes = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        { if (bytes.Length + count > maximum) throw new InvalidDataException("Stored data exceeds budget."); bytes.Write(buffer, 0, count); }
        return bytes.ToArray();
    }
    internal static async Task<FileStream> Lock(string path, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35)
            { if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Store writer lock timed out.", ex); await Task.Delay(20, ct); }
        }
    }
}
