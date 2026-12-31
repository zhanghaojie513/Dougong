using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;

namespace Dougong.Evolution;

/// <summary>
/// Local immutable Skill storage with explicit, atomic activation and durable session pinning.
/// The store registers no background optimizer, model-callable promotion tool or deletion.
/// </summary>
public sealed class SkillVersionStore
{
    /// <summary>Maximum UTF-8 bytes accepted for one Skill.</summary>
    public const int MaximumSkillBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Regex NamePattern = new(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.CultureInvariant);
    private static readonly Regex HashPattern = new(@"\A[A-F0-9]{64}\z", RegexOptions.CultureInvariant);
    private readonly string _root;
    private sealed record VersionManifest(int Schema, SkillVersion Version);
    private sealed record ActivationManifest(int Schema, SkillActivation Activation);
    private sealed record BindingManifest(int Schema, SkillSessionBinding Binding);

    /// <summary>Open a local store. All writers must use this API and the same root.</summary>
    public SkillVersionStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        foreach (var child in new[] { "versions", "active", "sessions", "locks", "staging", "runs", "evaluations" })
            Directory.CreateDirectory(Path.Combine(_root, child));
    }

    /// <summary>Import exact Markdown text without activating it. Reimporting identical content is idempotent.</summary>
    public async Task<SkillVersion> ImportAsync(string markdown, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var bytes = Utf8.GetBytes(markdown);
        if (bytes.Length > MaximumSkillBytes) throw new ArgumentException("Skill exceeds the UTF-8 size limit.", nameof(markdown));
        var metadata = Parse(markdown);
        var version = new SkillVersion(metadata.Name!, Hash(bytes), bytes.Length);
        var destination = VersionDirectory(version);
        if (Directory.Exists(destination)) { _ = await ReadMarkdownAsync(version, cancellationToken); return version; }
        var staging = Path.Combine(_root, "staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            await WriteNewAsync(Path.Combine(staging, "SKILL.md"), bytes, cancellationToken);
            await WriteNewAsync(Path.Combine(staging, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(new VersionManifest(1, version), Json), cancellationToken);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            cancellationToken.ThrowIfCancellationRequested();
            try { Directory.Move(staging, destination); }
            catch (IOException) when (Directory.Exists(destination))
            {
                // A concurrent identical import may have won. Never overwrite a published snapshot.
                _ = await ReadMarkdownAsync(version, cancellationToken);
            }
            return version;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    /// <summary>Import a bounded UTF-8 file; its path is not retained in the version identity.</summary>
    public async Task<SkillVersion> ImportFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return await ImportAsync(Utf8.GetString(await ReadBoundedAsync(path, MaximumSkillBytes, cancellationToken)), cancellationToken);
    }

    /// <summary>Read a snapshot, verifying manifest, exact bytes, length and declared name.</summary>
    public async Task<string> ReadMarkdownAsync(SkillVersion version, CancellationToken cancellationToken = default)
    {
        Validate(version);
        var directory = VersionDirectory(version);
        var manifest = Decode<VersionManifest>(await ReadBoundedAsync(Path.Combine(directory, "manifest.json"), 4096, cancellationToken));
        if (manifest.Schema != 1 || manifest.Version != version) throw new InvalidDataException("Snapshot manifest does not match its identity.");
        var bytes = await ReadBoundedAsync(Path.Combine(directory, "SKILL.md"), MaximumSkillBytes, cancellationToken);
        if (bytes.Length != version.ByteLength || Hash(bytes) != version.ContentHash) throw new InvalidDataException("Skill snapshot hash or length mismatch.");
        string markdown;
        try { markdown = Utf8.GetString(bytes); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Snapshot is not valid UTF-8.", ex); }
        if (Parse(markdown).Name != version.Name) throw new InvalidDataException("Declared Skill name differs from version identity.");
        return markdown;
    }

    /// <summary>List verified versions. Corrupt published versions fail the operation rather than being hidden.</summary>
    public async Task<IReadOnlyList<SkillVersion>> ListVersionsAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateName(name);
        var directory = Path.Combine(_root, "versions", name);
        if (!Directory.Exists(directory)) return Array.Empty<SkillVersion>();
        var versions = new List<SkillVersion>();
        foreach (var path in Directory.GetDirectories(directory).Order(StringComparer.Ordinal))
        {
            var manifest = Decode<VersionManifest>(await ReadBoundedAsync(Path.Combine(path, "manifest.json"), 4096, cancellationToken));
            ValidateStored(manifest.Version);
            if (manifest.Schema != 1 || manifest.Version.Name != name || Path.GetFileName(path) != manifest.Version.ContentHash)
                throw new InvalidDataException("Version directory and manifest differ.");
            _ = await ReadMarkdownAsync(manifest.Version, cancellationToken);
            versions.Add(manifest.Version);
        }
        return versions.AsReadOnly();
    }

    /// <summary>Read the current activation and verify its active snapshot; null means never activated.</summary>
    public Task<SkillActivation?> GetActiveAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateName(name);
        return ReadActiveAsync(name, cancellationToken);
    }

    /// <summary>
    /// Explicitly activate a verified version. expectedRevision must match current state (zero initially).
    /// Same-version activation is an idempotent no-op after the revision check.
    /// </summary>
    public async Task<SkillActivation> ActivateAsync(SkillVersion version, long expectedRevision, string reason,
        CancellationToken cancellationToken = default)
    {
        Validate(version); ValidateChange(expectedRevision, reason);
        using var lease = await AcquireAsync(version.Name, cancellationToken);
        var current = await ReadActiveAsync(version.Name, cancellationToken);
        CheckRevision(current, expectedRevision);
        _ = await ReadMarkdownAsync(version, cancellationToken);
        if (current?.Version == version) return current;
        var next = new SkillActivation(checked(expectedRevision + 1), version, current?.Version, reason, DateTimeOffset.UtcNow);
        await PublishAsync(ActivePath(version.Name), new ActivationManifest(1, next), overwrite: true, cancellationToken);
        return next;
    }

    /// <summary>Explicitly restore the previous version. Repeated rollback swaps the last two versions.</summary>
    public async Task<SkillActivation> RollbackAsync(string name, long expectedRevision, string reason,
        CancellationToken cancellationToken = default)
    {
        ValidateName(name); ValidateChange(expectedRevision, reason);
        using var lease = await AcquireAsync(name, cancellationToken);
        var current = await ReadActiveAsync(name, cancellationToken);
        CheckRevision(current, expectedRevision);
        var previous = current?.PreviousVersion ?? throw new InvalidOperationException("No previous version is available.");
        _ = await ReadMarkdownAsync(previous, cancellationToken);
        var next = new SkillActivation(checked(expectedRevision + 1), previous, current!.Version, reason, DateTimeOffset.UtcNow);
        await PublishAsync(ActivePath(name), new ActivationManifest(1, next), overwrite: true, cancellationToken);
        return next;
    }

    /// <summary>
    /// Bind one Skill to a stable session ID. Reopening the same binding restores its original version,
    /// including after activation or rollback; the returned tool reads only its verified in-memory copy.
    /// </summary>
    public async Task<PinnedSkillSession> BindSessionAsync(string sessionId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId); ValidateName(name);
        if (sessionId.Length > 256) throw new ArgumentException("Session ID is too long.", nameof(sessionId));
        using var lease = await AcquireAsync(name, cancellationToken);
        var path = Path.Combine(_root, "sessions", Hash(Utf8.GetBytes(sessionId)), name + ".json");
        SkillSessionBinding binding;
        if (File.Exists(path))
        {
            var record = Decode<BindingManifest>(await ReadBoundedAsync(path, 8192, cancellationToken));
            binding = record.Binding;
            if (record.Schema != 1 || binding is null || binding.SessionId != sessionId || binding.Version is null
                || binding.Version.Name != name || binding.ActivationRevision < 1)
                throw new InvalidDataException("Session binding does not match this session and Skill.");
        }
        else
        {
            var current = await ReadActiveAsync(name, cancellationToken) ?? throw new InvalidOperationException("Skill has no active version.");
            binding = new(sessionId, current.Version, current.Revision);
        }
        ValidateStored(binding.Version);
        var markdown = await ReadMarkdownAsync(binding.Version, cancellationToken);
        if (!File.Exists(path)) await PublishAsync(path, new BindingManifest(1, binding), overwrite: false, cancellationToken);
        return new PinnedSkillSession(binding, markdown);
    }

    private async Task<SkillActivation?> ReadActiveAsync(string name, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = await ReadBoundedAsync(ActivePath(name), 16384, ct); }
        catch (FileNotFoundException) { return null; }
        var record = Decode<ActivationManifest>(bytes);
        var active = record.Activation;
        if (record.Schema != 1 || active is null || active.Version is null || active.Version.Name != name || active.Revision < 1
            || string.IsNullOrWhiteSpace(active.Reason) || active.Reason.Length > 1000 || active.ChangedAt == default)
            throw new InvalidDataException("Invalid activation state.");
        ValidateStored(active.Version);
        if (active.PreviousVersion is { } previous)
        {
            ValidateStored(previous);
            if (previous.Name != name) throw new InvalidDataException("Previous version belongs to another Skill.");
        }
        _ = await ReadMarkdownAsync(active.Version, ct);
        return active;
    }

    private async Task<FileStream> AcquireAsync(string name, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(_root, "locks", name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            // EAGAIN/EWOULDBLOCK is 11 on Linux, 35 on macOS; Windows uses sharing/lock violations.
            catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Timed out waiting for the Skill store writer lock.", ex);
                await Task.Delay(20, ct);
            }
        }
    }

    private static async Task PublishAsync<T>(string path, T value, bool overwrite, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await WriteNewAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(value, Json), ct);
            ct.ThrowIfCancellationRequested();
            await HarnessFiles.MovePublishedAsync(temporary, path, overwrite, ct);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
        stream.Flush(flushToDisk: true);
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, int maximum, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (bytes.Length + count > maximum) throw new InvalidDataException("Stored file exceeds its size limit.");
            bytes.Write(buffer, 0, count);
        }
        return bytes.ToArray();
    }

    internal string CreateEvolutionRun()
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(_root, "runs", id));
        return id;
    }
    internal Task WriteEvolutionJournalAsync(string runId, object journal) =>
        PublishAsync(Path.Combine(_root, "runs", runId, "journal.json"), journal, true, CancellationToken.None);
    internal bool ValidationSetUsed(string name, string setId) => File.Exists(ValidationClaimPath(name, setId));
    internal async Task<bool> ClaimValidationAsync(string name, string setId, string runId, string planHash, CancellationToken ct)
    {
        var path = ValidationClaimPath(name, setId);
        FileStream stream;
        try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
        catch (IOException) when (File.Exists(path)) { return false; }
        await using (stream)
        {
            await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, runId, planHash, claimedAt = DateTimeOffset.UtcNow }, Json), ct);
            await stream.FlushAsync(ct); stream.Flush(true);
        }
        return true;
    }
    private string ValidationClaimPath(string name, string setId) => Path.Combine(_root, "evaluations", Hash(Utf8.GetBytes(name + "\n" + setId)) + ".json");

    private string VersionDirectory(SkillVersion version) => Path.Combine(_root, "versions", version.Name, version.ContentHash);
    private string ActivePath(string name) => Path.Combine(_root, "active", name + ".json");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static T Decode<T>(byte[] bytes)
    {
        try { return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Missing store record."); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid store JSON.", ex); }
    }
    internal static (SkillMetadata Metadata, string Content) SplitMarkdown(string markdown) =>
        SkillFrontmatter.Split(markdown.StartsWith('\uFEFF') ? markdown[1..] : markdown);

    private static SkillMetadata Parse(string markdown)
    {
        var (metadata, body) = SplitMarkdown(markdown);
        if (metadata.Name is null || string.IsNullOrWhiteSpace(metadata.Description) || string.IsNullOrWhiteSpace(body))
            throw new InvalidDataException("SKILL.md must declare a name, description and nonempty body.");
        ValidateName(metadata.Name);
        return metadata;
    }
    internal static void ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var reserved = name is "con" or "prn" or "aux" or "nul"
            || name.Length == 4 && (name.StartsWith("com", StringComparison.Ordinal) || name.StartsWith("lpt", StringComparison.Ordinal)) && name[3] is >= '1' and <= '9';
        if (name.Length > 64 || !NamePattern.IsMatch(name) || reserved)
            throw new ArgumentException("Skill name must be at most 64 kebab-case characters and not a reserved device name.", nameof(name));
    }
    private static void Validate(SkillVersion version)
    {
        ArgumentNullException.ThrowIfNull(version); ValidateName(version.Name);
        if (version.ContentHash is null || !HashPattern.IsMatch(version.ContentHash) || version.ByteLength is < 1 or > MaximumSkillBytes)
            throw new ArgumentException("Invalid Skill version identity.", nameof(version));
    }
    private static void ValidateStored(SkillVersion version)
    {
        try { Validate(version); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid stored version identity.", ex); }
    }
    private static void ValidateChange(long expectedRevision, string reason)
    {
        if (expectedRevision < 0) throw new ArgumentOutOfRangeException(nameof(expectedRevision));
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (reason.Length > 1000) throw new ArgumentException("Reason exceeds 1000 characters.", nameof(reason));
    }
    private static void CheckRevision(SkillActivation? current, long expected)
    {
        if ((current?.Revision ?? 0) != expected) throw new InvalidOperationException("Activation revision changed. Read current state and retry explicitly.");
    }
}
