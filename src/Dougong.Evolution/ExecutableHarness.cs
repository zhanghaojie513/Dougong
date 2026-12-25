using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dougong.Evolution;

/// <summary>A content-addressed executable package. Resolving it does not grant execution permission.</summary>
public sealed record HarnessExtensionReference(string PackageHash, string Contract = "submission-continuation.v1");
public sealed record HarnessExtensionFile(string Path, string Sha256);
public sealed record HarnessExtensionManifest(string Contract, string EntryPoint, IReadOnlyList<HarnessExtensionFile> Files);

/// <summary>Host facts only. The extension cannot reset deadlines, request counts or create receipts.</summary>
public sealed record HarnessExecutionCheckpoint(bool NativeCompleted, bool Truncated, bool Submitted, string SourceHash,
    int RequestsUsed, int MaximumRequests, int ContinuationAttempts, decimal RemainingSeconds, decimal RequiredReserveSeconds);
public sealed record HarnessExecutionDirective(bool ContinueSubmission);
public interface IHarnessExecutableExtension
{
    Task<HarnessExecutionDirective> DecideAsync(HarnessExecutionCheckpoint checkpoint, CancellationToken cancellationToken);
}

/// <summary>Independent enforcement applies even when candidate code returns an invalid or permissive decision.</summary>
public static class HarnessExecutionBoundary
{
    public static bool AllowsContinuation(HarnessExecutionCheckpoint c) => c.NativeCompleted && !c.Submitted
        && c.RequestsUsed >= 0 && c.MaximumRequests > 0 && c.RequestsUsed < c.MaximumRequests
        && c.ContinuationAttempts is >= 0 and < 2 && c.RequiredReserveSeconds >= 10
        && c.RemainingSeconds >= c.RequiredReserveSeconds;
}

/// <summary>Bounded package format for host-selected .NET worker artifacts. Not an OS sandbox.</summary>
public static class HarnessExtensionPackages
{
    private const int MaximumPackageBytes = 16 * 1024 * 1024;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static void ValidateReference(HarnessExtensionReference reference)
    {
        if (reference.Contract is not (HarnessExtensionContracts.SubmissionContinuation or HarnessExtensionContracts.AgentPlugin)
            || reference.PackageHash is null || reference.PackageHash.Length != 64
            || reference.PackageHash.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("Invalid execution extension reference.");
    }
    private static void FileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            || name is "." or ".." || name == "manifest.json") throw new InvalidDataException("Require a plain artifact file name.");
    }
    public static Task<HarnessExtensionReference> CreateAsync(string artifactDirectory, string entryPoint,
        IReadOnlyList<string> files, string packageDirectory, CancellationToken ct = default) =>
        CreateAsync(artifactDirectory, entryPoint, files, packageDirectory, HarnessExtensionContracts.SubmissionContinuation, ct);

    public static async Task<HarnessExtensionReference> CreateAsync(string artifactDirectory, string entryPoint,
        IReadOnlyList<string> files, string packageDirectory, string contract, CancellationToken ct = default)
    {
        if (contract is not (HarnessExtensionContracts.SubmissionContinuation or HarnessExtensionContracts.AgentPlugin))
            throw new InvalidDataException("Unsupported execution extension contract.");
        FileName(entryPoint);
        if (!entryPoint.EndsWith(".dll", StringComparison.Ordinal) || files.Count is < 1 or > 32
            || files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count || !files.Contains(entryPoint)) throw new InvalidDataException("Invalid package inventory.");
        var content = new Dictionary<string, byte[]>(StringComparer.Ordinal); long size = 0;
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            FileName(file); var path = Path.Combine(artifactDirectory, file);
            if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("No linked package artifacts.");
            var bytes = await File.ReadAllBytesAsync(path, ct); size += bytes.Length;
            if (size > MaximumPackageBytes) throw new InvalidDataException("Package too large.");
            content.Add(file, bytes);
        }
        var manifest = new HarnessExtensionManifest(contract, entryPoint, content.Select(p => new HarnessExtensionFile(p.Key, Hash(p.Value))).ToArray());
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            content.Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, HarnessBundleRules.Json));
            foreach (var item in content.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(item.Key); entry.LastWriteTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                await using var stream = entry.Open(); await stream.WriteAsync(item.Value, ct);
            }
        }
        var package = memory.ToArray(); if (package.Length > MaximumPackageBytes) throw new InvalidDataException("Package too large.");
        var reference = new HarnessExtensionReference(Hash(package), contract); Directory.CreateDirectory(packageDirectory);
        var target = Resolve(packageDirectory, reference);
        if (!File.Exists(target))
        {
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, package, ct);
                try { File.Move(temporary, target, overwrite: false); } catch (IOException) when (File.Exists(target)) { /* concurrent identical import; verify below */ }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        await VerifyAsync(packageDirectory, reference, ct);
        return reference;
    }
    public static string Resolve(string packageDirectory, HarnessExtensionReference reference)
    { ValidateReference(reference); return Path.Combine(Path.GetFullPath(packageDirectory), reference.PackageHash.ToUpperInvariant() + ".zip"); }

    public static async Task<HarnessExtensionManifest> VerifyAsync(string packageDirectory, HarnessExtensionReference reference, CancellationToken ct = default)
        => (await ReadAsync(packageDirectory, reference, ct)).Manifest;

    internal static async Task<(HarnessExtensionManifest Manifest, Dictionary<string, byte[]> Files)> ReadAsync(string directory, HarnessExtensionReference reference, CancellationToken ct)
    {
        var path = Resolve(directory, reference);
        if (new FileInfo(path).Length > MaximumPackageBytes) throw new InvalidDataException("Package too large.");
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (!Hash(bytes).Equals(reference.PackageHash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Package hash mismatch.");
        using var memory = new MemoryStream(bytes); using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 2 or > 33) throw new InvalidDataException("Invalid archive inventory.");
        long declaredTotal = 0;
        foreach (var e in zip.Entries)
        {
            if (e.Length < 0 || e.Length > MaximumPackageBytes || (declaredTotal += e.Length) > MaximumPackageBytes)
                throw new InvalidDataException("Invalid archive inventory.");
        }
        var content = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long actualTotal = 0;
        var chunk = new byte[8192];
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName != "manifest.json") FileName(entry.FullName);
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("No archive symlinks.");
            await using var stream = entry.Open();
            using var item = new MemoryStream();
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                actualTotal += read;
                if (actualTotal > MaximumPackageBytes) throw new InvalidDataException("Package decompressed size exceeds limit.");
                item.Write(chunk, 0, read);
            }
            if (!content.TryAdd(entry.FullName, item.ToArray())) throw new InvalidDataException("Duplicate archive entry.");
        }
        if (!content.Remove("manifest.json", out var raw)) throw new InvalidDataException("Missing manifest.");
        var manifest = JsonSerializer.Deserialize<HarnessExtensionManifest>(raw, HarnessBundleRules.Json) ?? throw new InvalidDataException("Missing manifest.");
        FileName(manifest.EntryPoint);
        if (manifest.Contract != reference.Contract || !manifest.EntryPoint.EndsWith(".dll", StringComparison.Ordinal) || !content.ContainsKey(manifest.EntryPoint)
            || manifest.Files is null || manifest.Files.Count != content.Count || manifest.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != content.Count)
            throw new InvalidDataException("Invalid manifest.");
        foreach (var file in manifest.Files)
        {
            FileName(file.Path);
            if (!content.TryGetValue(file.Path, out var data) || Hash(data) != file.Sha256) throw new InvalidDataException("Artifact hash mismatch.");
        }
        return (manifest, content);
    }

    /// <summary>Explicit host-authorized local process execution. Use a host container/VM adapter for untrusted workers.</summary>
    public static IHarnessExecutableExtension OpenLocalProcess(string packageDirectory, HarnessExtensionReference reference)
    {
        ValidateReference(reference);
        if (reference.Contract != HarnessExtensionContracts.SubmissionContinuation)
            throw new InvalidDataException("OpenLocalProcess only supports submission-continuation.v1 packages.");
        return new LocalProcessExtension(packageDirectory, reference);
    }

    private sealed class LocalProcessExtension(string directory, HarnessExtensionReference reference) : IHarnessExecutableExtension
    {
        public async Task<HarnessExecutionDirective> DecideAsync(HarnessExecutionCheckpoint checkpoint, CancellationToken ct)
        {
            if (!HarnessExecutionBoundary.AllowsContinuation(checkpoint)) return new(false);
            var package = await ReadAsync(directory, reference, ct);
            var work = Path.Combine(Path.GetTempPath(), "dougong-extension-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
            try
            {
                foreach (var file in package.Files) await File.WriteAllBytesAsync(Path.Combine(work, file.Key), file.Value, ct);
                var start = new ProcessStartInfo("dotnet") { WorkingDirectory = work, UseShellExecute = false,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add(Path.Combine(work, package.Manifest.EntryPoint));
                IsolatedHarnessPlugin.SanitizeWorkerEnvironment(start, work);
                using var process = Process.Start(start) ?? throw new IOException("Could not start extension.");
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(Math.Min(10, (double)checkpoint.RemainingSeconds)));
                async Task<string> Read(StreamReader reader)
                {
                    var buffer = new char[1024]; var text = new System.Text.StringBuilder(); int count;
                    while ((count = await reader.ReadAsync(buffer.AsMemory(), limit.Token)) > 0)
                    { if (text.Length + count > 16384) throw new InvalidDataException("Extension output too large."); text.Append(buffer, 0, count); }
                    return text.ToString();
                }
                var stdout = Read(process.StandardOutput); var stderr = Read(process.StandardError);
                try
                {
                    await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(checkpoint, HarnessBundleRules.Json).AsMemory(), limit.Token);
                    process.StandardInput.Close();
                    var output = await stdout; await stderr; await process.WaitForExitAsync(limit.Token);
                    if (process.ExitCode != 0) throw new InvalidDataException("Extension failed.");
                    using var response = JsonDocument.Parse(output);
                    if (response.RootElement.ValueKind != JsonValueKind.Object || response.RootElement.EnumerateObject().Count() != 1
                        || !response.RootElement.TryGetProperty("continueSubmission", out var decision) || decision.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidDataException("Invalid execution directive.");
                    return new(decision.GetBoolean() && HarnessExecutionBoundary.AllowsContinuation(checkpoint));
                }
                finally
                {
                    if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
                    try { await Task.WhenAll(stdout, stderr); } catch (Exception) { /* primary exception retains the failure */ }
                }
            }
            finally { OwnedDirectory.Delete(work); }
        }
    }
}
