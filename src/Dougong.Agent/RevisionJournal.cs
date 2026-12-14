using System.Text;
using System.Text.Json;

namespace Dougong.Agent;

/// <summary>Shared single-writer journal for immutable, validated revision snapshots.</summary>
internal sealed class RevisionJournal<T>(FileStream stream) : IAsyncDisposable where T : class
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<T> _history = [];
    private bool _disposed;
    private bool _faulted;
    public string FilePath => stream.Name;

    public static async Task<RevisionJournal<T>> OpenAsync(string path, Action<T, IReadOnlyList<T>> validate,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var file = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            4096, FileOptions.Asynchronous);
        var journal = new RevisionJournal<T>(file);
        try
        {
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct).ConfigureAwait(false);
            var bytes = buffer.ToArray();
            var length = Array.LastIndexOf(bytes, (byte)'\n') + 1;
            var text = new UTF8Encoding(false, true).GetString(bytes, 0, length);
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var item = JsonSerializer.Deserialize<T>(line) ?? throw new InvalidDataException("Empty revision record.");
                validate(item, journal._history);
                journal._history.Add(item);
            }
            if (bytes.Length != length) file.SetLength(length);
            file.Position = length;
            return journal;
        }
        catch { await file.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task<T[]> ReadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { EnsureUsable(); return _history.Select(Clone).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task<T> AppendAsync(Func<IReadOnlyList<T>, T> create, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureUsable();
            var item = Clone(create(_history));
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(item) + "\n");
            var start = stream.Length;
            try
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            catch
            {
                _faulted = true;
                stream.SetLength(start);
                stream.Position = start;
                stream.Flush(flushToDisk: true);
                throw;
            }
            _history.Add(item);
            return Clone(item);
        }
        finally { _gate.Release(); }
    }

    private static T Clone(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted) throw new IOException("Revision journal must be reopened after a failed write.");
    }
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            await stream.DisposeAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
