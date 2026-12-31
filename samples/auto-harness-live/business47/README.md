# 业务函数跨仓对照

公开计分和 SDK 复核均不调用模型。在工作区根目录执行。

```sh
python3.12 -B samples/auto-harness-live/business47/audit47.py public
dotnet build samples/auto-harness-live -c Release --no-restore
python3.12 -B samples/auto-harness-live/gate_business47.py audit
(cd samples/auto-harness-live && python3.12 -B -m unittest discover -p 'test_*.py')
dotnet test --project tests/Dougong.Evolution.Tests -c Release --no-restore
```

公开审计检查分组、选择摘要、位图、计量和跨批去重。证明响应内容与执行一致还需本机原始回执。下列命令需原 artifacts/transfer47 目录、对应 Git 对象、原 Python 3.12.16、macOS sandbox-exec、deps 中的 Markdown 3.10.2 和第 46 批客户端。仅使用 audit 或 local 即可离线重放。

```sh
cd samples/auto-harness-live/business47
python3.12 -BW ignore grade47.py audit
python3.12 -BW ignore confirm47.py audit
python3.12 -BW ignore rescore.py audit
python3.12 -B audit47.py local
```

新实验使用独立工作区和空的结果目录。按照 tasks.json 与 confirm.json 中的仓库名克隆到 artifacts/transfer47/repos，目录名将斜杠替换为两个连字符。先在隔离环境审查夹具、依赖和仓库来源。函数执行器禁用网络、写入和子进程，对模型代码仍应使用独立受限机器。不要在凭据环境中直接运行第三方项目。研究样例中的 Python 进程负责模型派发，子进程仅接收测试输入、代码和最小环境。

依次执行 evolve47.py seal、evolve47.py run、grade47.py record、confirm47.py seal、confirm47.py run、rescore.py record、audit47.py record。两个 run 均会向本机已配置的 GLM 服务发送开源函数与公开样例并产生费用。中断请求不会自动补发。第二批仅复用开发记录。补充评分程序适配本批历史依赖，换仓后需独立核对依赖。两批结果写入后再运行上级目录的 gate_business47.py record。

## SDK 输出预算

`RepositoryRepair` 构造后可在初始化器中设置 `OutputTokenFloor = 16384` 和 `TruncationRetryTokenFloor = 32768`。两者均可选，需确认提供方支持额度。初始值取宿主下限和已有源码估算的较大值。截断后只有本来允许重试的模式才可提高下限。单答、协调评测和当前上游任务仍只发一次。预算不放宽补丁字节或编辑范围。每次 intent 与 request 回执记录 requestedOutputTokens。正式业务实验使用 Python 客户端的 8192/16384 设置，SDK 路径另外用测试客户端验证。

[评测结论](../../../docs/auto-harness-history/study-47/README.md)
