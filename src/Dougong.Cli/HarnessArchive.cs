using System.Security.Cryptography;
using System.Text.Json;
using Dougong.Evolution;

namespace Dougong.Cli;

// A portable directory of immutable objects and ordered, hash-linked manifests.
// Keep an independently backed-up copy of the latest digest to detect removal of the tail.
internal static class HarnessArchive
{
    private sealed record Snapshot(int Schema, string? Previous, DateTimeOffset At, HarnessCycle Cycle,
        SortedDictionary<string, string> Files);
    private static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static string ObjectPath(string archive, string hash) => Path.Combine(archive, "objects", hash);
    private static string[] History(string archive) =>
        Directory.GetFiles(Path.Combine(archive, "history"), "*.json").Order(StringComparer.Ordinal).ToArray();

    internal static void Save(string root, HarnessCycle cycle)
    {
        var archive = Path.Combine(root, "archive");
        Directory.CreateDirectory(Path.Combine(archive, "history"));
        var history = History(archive);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Add(string path)
        {
            var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            var data = File.ReadAllBytes(path);
            var hash = Digest(data);
            if (relative.StartsWith("inputs/", StringComparison.Ordinal) && Path.GetFileNameWithoutExtension(path) != hash)
                throw new InvalidDataException("Frozen package changed.");
            PackageHarness.Put(ObjectPath(archive, hash), data);
            files.Add(relative, hash);
        }
        Add(Path.Combine(root, "provider.json"));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var kind in new[] { "processed", "events", "reports", "roles", "inputs", "claimed", "plans", "deliveries", "store" })
        {
            var dir = Path.Combine(root, kind);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue;
                if (kind == "store" && !file.EndsWith(".json", StringComparison.Ordinal) &&
                    !Path.GetFileName(Path.GetDirectoryName(file))!.StartsWith("seen-", StringComparison.Ordinal)) continue;
                Add(file);
            }
        }
        string? previous = null;
        if (history.Length > 0)
        {
            var prior = File.ReadAllBytes(history[^1]);
            previous = Digest(prior);
            if (Path.GetFileName(history[^1]) != $"{history.Length - 1:D10}-{previous}.json")
                throw new InvalidDataException("Damaged archive head.");
            var last = JsonSerializer.Deserialize<Snapshot>(prior)!;
            if (cycle == last.Cycle && last.Files.Count == files.Count &&
                last.Files.All(entry => files.GetValueOrDefault(entry.Key) == entry.Value))
            {
                Console.Error.WriteLine($"archive {previous}");
                return;
            }
        }
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(1, previous, DateTimeOffset.UtcNow, cycle, files));
        var head = Digest(manifest);
        PackageHarness.Put(Path.Combine(archive, "history", $"{history.Length:D10}-{head}.json"), manifest);
        Console.Error.WriteLine($"archive {head}");
    }

    private sealed record Inspection(string Head, Snapshot Latest, int Count, int Objects);

    // Copy only referenced immutable objects. A history entry is published last, so
    // an interrupted transfer leaves the previously published prefix usable.
    private static Inspection Inspect(string root, string? expectedHead, string? copyTo = null)
    {
        var archive = Path.Combine(root, "archive");
        var history = History(archive);
        if (history.Length == 0) throw new InvalidDataException("Empty archive.");
        var verified = new HashSet<string>();
        string? previous = null;
        Snapshot? latest = null;
        for (var i = 0; i < history.Length; ++i)
        {
            var data = File.ReadAllBytes(history[i]);
            var hash = Digest(data);
            var snapshot = JsonSerializer.Deserialize<Snapshot>(data)!;
            if (snapshot.Schema != 1 || snapshot.Previous != previous || Path.GetFileName(history[i]) != $"{i:D10}-{hash}.json" ||
                !snapshot.Files.ContainsKey("provider.json") || !snapshot.Files.ContainsKey("store/active/package-inventory.json"))
                throw new InvalidDataException("Invalid snapshot chain.");
            latest = snapshot;
            foreach (var (path, id) in snapshot.Files)
            {
                if (path.Contains('\\') || path.Contains(':') || path.Split('/').Any(c => c is "" or "." or "..") ||
                    path.Split('/')[0] is not ("provider.json" or "processed" or "events" or "reports" or "roles" or
                        "inputs" or "claimed" or "plans" or "deliveries" or "store"))
                    throw new InvalidDataException("Invalid archive path.");
                if (id.Length != 64 || !id.All(char.IsAsciiHexDigitUpper) ||
                    (path.StartsWith("inputs/", StringComparison.Ordinal) && path != $"inputs/{id}.nupkg"))
                    throw new InvalidDataException("Invalid archive reference.");
                if (!verified.Add(id)) continue;
                var bytes = File.ReadAllBytes(ObjectPath(archive, id));
                if (Digest(bytes) != id) throw new InvalidDataException("Damaged object.");
                if (copyTo != null) PackageHarness.Put(ObjectPath(copyTo, id), bytes);
            }
            if (copyTo != null) PackageHarness.Put(Path.Combine(copyTo, "history", Path.GetFileName(history[i])), data);
            previous = hash;
        }
        if (expectedHead != null && previous != expectedHead) throw new InvalidDataException("Unexpected archive head.");
        return new(previous!, latest!, history.Length, verified.Count);
    }

    internal static int Verify(string root, string? expectedHead)
    {
        var result = Inspect(root, expectedHead);
        Terminal.Output.Line(JsonSerializer.Serialize(new { snapshots = result.Count, objects = result.Objects, head = result.Head }));
        return 0;
    }

    internal static int Backup(string root, string destination)
    {
        // The host must provision this directory on the intended storage first.
        if (!Directory.Exists(destination) || Path.GetRelativePath(root, destination) == ".")
            throw new InvalidDataException("Expected a separate backup directory.");
        using var lease = new FileStream(Path.Combine(destination, "backup.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var archive = Path.Combine(destination, "archive");
        var source = History(Path.Combine(root, "archive"));
        if (Directory.Exists(Path.Combine(archive, "history")))
        {
            var prior = History(archive);
            if (prior.Length > source.Length || !prior.Select(Path.GetFileName).SequenceEqual(source.Take(prior.Length).Select(Path.GetFileName)))
                throw new InvalidDataException("Backup has divergent history.");
        }
        var saved = Inspect(root, null, archive);
        return Verify(destination, saved.Head);
    }

    internal static async Task<int> Restore(string backup, string destination, string expectedHead, CancellationToken ct)
    {
        destination = Path.TrimEndingDirectorySeparator(destination);
        if (Directory.Exists(destination) || File.Exists(destination) || string.IsNullOrWhiteSpace(expectedHead))
            throw new InvalidDataException("Restore requires a new target and a trusted digest.");
        var staging = destination + ".restore-" + Guid.NewGuid().ToString("N");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(staging);
        else Directory.CreateDirectory(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var archive = Path.Combine(staging, "archive");
            var saved = Inspect(backup, expectedHead, archive);
            Inspect(staging, expectedHead);
            foreach (var (path, hash) in saved.Latest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.Copy(ObjectPath(archive, hash), file);
            }
            var store = new HarnessBundleStore(Path.Combine(staging, "store"));
            var active = await store.GetActiveAsync("package-inventory", ct) ?? throw new InvalidDataException("No active bundle.");
            if (active.PreviousVersion != null) _ = await store.ReadAsync(active.PreviousVersion, ct);
            foreach (var path in saved.Latest.Files.Keys.Where(k => k.StartsWith("events/", StringComparison.Ordinal)))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                using var row = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(staging, path)));
                var binding = await store.FindBindingAsync(id, "package-inventory", ct);
                var input = row.RootElement.GetProperty("Input").GetString();
                if (binding == null || binding != row.RootElement.GetProperty("Binding").Deserialize<HarnessBundleBinding>() ||
                    !saved.Latest.Files.ContainsKey($"reports/{id}.json") || !saved.Latest.Files.ContainsKey($"inputs/{input}.nupkg"))
                    throw new InvalidDataException("Incomplete event evidence.");
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            Terminal.Output.Line(JsonSerializer.Serialize(new { head = saved.Head, revision = active.Revision, version = active.Version.ContentHash }));
            return 0;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }
}
