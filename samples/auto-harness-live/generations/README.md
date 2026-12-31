# 可执行搜索程序实验

[第 42 批记录与离线审计](../../../docs/auto-harness-history/study-42/README.md)说明实验的输入、基准和限制。重复相同任务只能用于复现。

依赖 macOS、sandbox-exec、Git、Python 3.12、Node.js 26、.NET 11 和已还原的项目依赖。从仓库根目录执行。先审查任务和探针。准备阶段会克隆缺失的公开仓库，并在隔离进程运行上游代码。请勿在其他实验运行时覆盖共享 CLI。以下命令使用新目录并冻结任务、程序和运行时摘要。

```sh
d=samples/auto-harness-live/generations
mkdir -p artifacts/transfer42
export DOUGONG_GENERATION_DIR="$(mktemp -d "$PWD/artifacts/transfer42/repeat.XXXXXXXX")"
dotnet build samples/auto-harness-live -c Release --no-restore -o "$PWD/artifacts/transfer42/cli"
python3.12 -B "$d/run.py" seal
```

完成本地 Desktop 的 Anthropic 协议 glm-5.3-flash 配置后，以下第一条命令将消耗真实模型额度，最多 75 次派发。第二条命令仅重放刚刚生成的同版本记录。保留原始目录，已有派发开始记录的请求不会自动重发。运行器只生成候选和评测结果，不写入上游或激活策略。

```sh
python3.12 -B "$d/run.py" run
python3.12 -B "$d/run.py" audit
```
