# 第 53 批运行说明

## 从已提交摘要复算

在项目根目录运行，需要 Python 3.12 和 PATH 中的 Node（共用的历史模块启动时检查路径）。无需 API 凭据、外部仓库或网络。脚本会在 artifacts 下创建空的工作目录。

```bash
d=samples/auto-harness-live/evidence53
python3.12 "$d/test_evidence.py"
python3.12 "$d/offline.py"
```

offline.py 从 [features.json](../../../docs/auto-harness-history/study-53/features.json) 恢复各仓历史特征频数，重新拟合三种模型、复算逐仓结果和在线选择，遍历九题的全部顺序。[results.json](../../../docs/auto-harness-history/study-53/results.json) 保留各候选的补丁及回执摘要、盲测结果、扩展测试范围和诊断统计。公开摘要只能复核统计与选择逻辑，不能独立证明服务调用、源码来源或判分过程。

## 本地原始回执回放

完整运行还依赖 macOS sandbox-exec、artifacts/transfer53 下原始响应、仓库历史和依赖，未随源码分发。repos 按组织名、两个短横线和仓库名命名。deps 沿用第 52 批，extra/repos 指向同一批仓库，extra/deps 是增加 pandas、requests、tornado、hypothesis 等测试依赖的副本。历史学习另需第 52 批祖先仓库。沙箱禁用网络、创建子进程和临时目录以外的写入。部分套件无法运行。相同提交在不同环境下可能表现不同。

```bash
set -e
d=samples/auto-harness-live/evidence53
python3.12 "$d/recover.py"
python3.12 "$d/contracts.py"
python3.12 "$d/forecast.py"
python3.12 "$d/trial.py" --replay
python3.12 "$d/grade.py"
python3.12 "$d/extension.py"
python3.12 "$d/review.py"
python3.12 "$d/audit.py"
python3.12 "$d/order.py"
python3.12 "$d/expanded.py"
```

首次盲评后更正了旧失败对照并格式化代码。--replay 核对原 seal 中全部请求、响应、候选、任务、运行记录和共享执行器，允许 mine.py、trial.py、grade.py 的源码摘要变化，生成独立的 verified.seal。后续运行校验该封存。原评分保留在 scores，更正结果保存在 corrected。audit.py 在有初次评分时列出初次评分混入的原有失败。expanded.py 对过关补丁扩大原测试范围。父版本不能稳定运行的文件组会递归拆分，仍不能运行的单文件记录在 excluded。候选无法复验时保留错误。

## 新实验

使用独立工作副本和空的 artifacts/transfer53。mine.py 通过 Git 提交标题与文件名筛选问题，prepare.py 只向覆盖搜索提供父版信息。对新仓库池重新检查重复来源，分别生成 tasks.json 和 blind.json。recover.py 只用仓库名、父提交和标题复核定位与覆盖。额外的清单 extra.json 与 extra-blind.json 采用相同分离方式，extension.py 复核全部测试路径。当前学习脚本和顺序分析按报告所列批次规模设计。

新实验用 trial.py --live 生成回执，之后才能运行 grade.py。extension.py --live 接续在线历史。review.py --live 是事后诊断，另行计费。三者使用 verified46/live.py 的本地 GLM 配置。不要将私有源码发给未授权的服务。存在 started 标记却没有响应时停止，避免重复调用。offline.py --export 仅用于再生成公开摘要，会覆盖文档目录的两个 JSON 文件。
