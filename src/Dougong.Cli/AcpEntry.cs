using Dougong.Acp;
using Dougong.Agent;
using Dougong.Ai;

namespace Dougong.Cli;

/// <summary>
/// ACP Agent 端入口：从 stdin 读协议帧，向 stdout 写协议帧，日志一律走 stderr。
/// </summary>
internal static class AcpEntry
{
    public static async Task<int> RunAsync()
    {
        // 与 REPL 入口走同一个解析路径：两个入口的 provider 来源必须一致。
        var acpResolveError = ChatClientFactory.TryResolve(null, out var acpCatalog, out _);
        if (acpResolveError is not null)
        {
            Console.Error.WriteLine($"[acp] provider 配置有问题：{acpResolveError}");
            return 2;
        }

        var config = acpCatalog?.Selected;
        if (config is null || string.IsNullOrWhiteSpace(config.Model))
        {
            Console.Error.WriteLine(
                "[acp] 没有可用的 provider：请写 ~/.dougong/config.toml，"
                + "或设 DOUGONG_PROVIDER_BASE / MODEL / KEY 环境变量。");
            return 2;
        }

        Console.Error.WriteLine($"[acp] dougong 作为 ACP Agent 启动，模型={config.Model}");

        using var client = ChatClientFactory.Create(config, OutboundHttp.Create(Log.Warning));

        AcpAgentHost? host = null;

        host = new AcpAgentHost(
            Console.OpenStandardInput(),
            Console.OpenStandardOutput(),
            async context =>
            {
                var sessionDir = DougongHome.SessionsDirectory;
                var storePath = context.StorePath
                    ?? Path.Combine(sessionDir, $"{context.SessionId}.jsonl");

                IToolApprover approver = host is null
                    ? new DenyAllApprover("ACP host 尚未就绪，按拒绝处理。")
                    : new AcpApprover(() => host!, context.SessionId);

                return await AcpComposition.ComposeAsync(
                    context, client, approver, storePath, Console.Error,
                    hostAccessor: () => host!);
            },
            storeResolver: sessionId =>
            {
                var sessionDir = DougongHome.SessionsDirectory;
                var candidate = Path.Combine(sessionDir, $"{sessionId}.jsonl");
                return File.Exists(candidate) ? candidate : null;
            },
            listRoots:
            [
                DougongHome.SessionsDirectory
            ]);

        await host.RunAsync();
        return 0;
    }

    /// <summary>兜底审批器：在 ACP host 尚未就绪等异常装配状态下默认拒绝。</summary>
    private sealed class DenyAllApprover(string reason) : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(
            ToolApprovalRequest request, CancellationToken cancellationToken = default)
        {
            Console.Error.WriteLine($"[acp] 拒绝工具 '{request.Tool.Name}'：{reason}");
            return ValueTask.FromResult(ToolApprovalDecision.Deny(reason));
        }
    }
}
