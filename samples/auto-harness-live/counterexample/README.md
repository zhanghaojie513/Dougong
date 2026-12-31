# 反例驱动修复实验

使用 Python 3.12、Node 26、macOS sandbox-exec、Git、.NET 11。模型和仓库源码均视为不可信数据。样例限制网络、写入、进程创建和部分文件读取。Node vm 本身不提供安全隔离。处理未知仓库时应在专用的隔离运行环境内执行，分离模型客户端和执行凭据。

## 已有评测复核

从仓库根目录运行。第一条验证公开汇总。后两条需要本地 artifacts/transfer44 中的冻结回执、编译产物、运行时和 Git 对象，不调用模型。

```sh
python3.12 -B samples/auto-harness-live/audit_counterexamples.py
python3.12 -B samples/auto-harness-live/audit_counterexamples.py --local
python3.12 -B samples/auto-harness-live/challenge_counterexamples.py
```

本地审计会核对 ZIP、派发、输入与响应摘要、补丁、策略、隐藏验收及费用，再从原始响应重新执行两套流程。公开摘要不能代替原始回执。--archive 和 --record 只供新实验首次生成本地归档和压力检查记录。

## 新评测

在新的干净工作区运行。seal 预检和固定输入，可能从 GitHub 获取仓库。run 读取本机模型配置，产生真实调用费用。重复执行不会重发已经记录的派发。不要覆盖已有实验目录或重编译其冻结产物。

```sh
sample=samples/auto-harness-live
out="$PWD/artifacts/transfer44"
dotnet build "$sample" -c Release -o "$out/cli"
python3.12 -B "$sample/counterexample/study.py" seal
python3.12 -B "$sample/counterexample/study.py" run
python3.12 -B "$sample/counterexample/study.py" audit
dotnet build "$sample" -c Release -o "$out/sdk-cli"
python3.12 -B "$sample/counterexample_sdk.py" seal
python3.12 -B "$sample/counterexample_sdk.py" run
python3.12 -B "$sample/counterexample_sdk.py" audit
```

## SDK 接入

1. 宿主固定原始源码和公开、私验种子。对文本参数可调用 RepositoryProbeGenerator.ExpandAsync，传入排除输入、预算、隔离的原版和独立参考执行器。返回 null 表示不支持该输入。生成器重复观测以拒绝不稳定输出。宿主应先将输入和观测规范化，包含异常与关注的调用后状态。
2. 把公开和生成的 RepositoryProbe 作为 feedback，独立私验作为 holdout。两组都要含失败和不变控制。调用 RepositoryCounterexamples.SearchAsync，提供合成、从原版应用、隔离观测三个回调。观测缺失会中止，重复或无效算子消耗预算。不要将私验结果放入模型上下文。
3. 只有 VerifiedPatch 非空时才交给后续仓库测试及审查。保留 Attempts 中的算子、补丁和证据摘要。SDK 不自动部署结果。

见 [SDK 集成示例](../CounterexampleStudy.cs)、[模型与沙箱宿主](../counterexample_sdk.py) 和 [文本输入生成测试](../../../tests/Dougong.Evolution.Tests/RepositoryProbeGeneratorTests.cs)。
