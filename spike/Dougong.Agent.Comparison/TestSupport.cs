using System.Diagnostics.Metrics;
using Dougong.Agent;
using Dougong.Ai;
using Microsoft.Extensions.AI;

namespace Dougong.Agent.Comparison;

/// <summary>测试辅助：读工具声明，不依赖 internal API。</summary>
internal static class TestToolDeclarations
{
    public static IReadOnlyList<ToolDescriptor> Read(ChatOptions? options) =>
        options.ReadToolDeclarations();
}

/// <summary>
/// 只观察"是否产生了输入 token 计量"的 listener，用于验证用量装饰器是否生效。
/// </summary>
internal sealed class DirectionalMeterListener : IDisposable
{
    private readonly MeterListener _listener = new();
    private volatile bool _sawInputTokens;
    private volatile bool _sawCalls;
    private volatile bool _sawUnreported;

    public DirectionalMeterListener()
    {
        _listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == DougongTelemetry.MeterName)
                l.EnableMeasurementEvents(instrument);
        };

        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
        {
            _ = value;
            _ = tags;
            _ = state;
            if (instrument.Name == DougongTelemetry.InputTokensInstrument) _sawInputTokens = true;
            if (instrument.Name == DougongTelemetry.CallsInstrument) _sawCalls = true;
            if (instrument.Name == DougongTelemetry.UnreportedCallsInstrument) _sawUnreported = true;
        });
    }

    public bool SawInputTokens => _sawInputTokens;
    public bool SawCalls => _sawCalls;
    public bool SawUnreported => _sawUnreported;

    public void Start() => _listener.Start();
    public void Dispose() => _listener.Dispose();
}

/// <summary>
/// 路径比较辅助：逐段展开符号链接，避免 macOS 下 <c>/var</c> → <c>/private/var</c>
/// 之类祖先目录符号链接导致 <c>pwd</c> 与 <see cref="Path.GetTempPath"/> 字面不等。
/// </summary>
internal static class TestPaths
{
    public static bool SameDirectory(string reported, string expected) =>
        Path.IsPathFullyQualified(reported) &&
        string.Equals(Canonicalize(reported), Canonicalize(expected),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Canonicalize(string path, int remainingLinks = 64)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        var segments = full[current.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);

            FileSystemInfo? target;
            try
            {
                target = Directory.ResolveLinkTarget(current, returnFinalTarget: false);
            }
            catch (IOException)
            {
                // 这一段不存在：后面没有链接可解析，按字面接上剩余各段。
                // 不能抛——比较的结论应是「不相等」，异常会盖住 shell 实际报了什么。
                return Path.Combine([current, .. segments[(i + 1)..]]);
            }

            if (target is null) continue;
            if (remainingLinks == 0) throw new IOException($"目录符号链接嵌套过深：{current}");

            // target.FullName 已按「链接所在目录」解析相对目标。
            // 目标本身的上级目录也可能是链接，例如 /tmp/real 中的 /tmp。
            current = Canonicalize(target.FullName, remainingLinks - 1);
        }

        return current;
    }
}
