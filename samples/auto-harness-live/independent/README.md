# 父提交证据与独立评分

需要 Python 3.12、macOS sandbox-exec、Node 26、Git、.NET 11。将不可信仓库和模型代码放在隔离环境中执行，模型客户端单独保管凭据。样例只加载目标模块，限制网络、写入和子进程。Node VM 本身不能作为安全边界。

## 本轮复核

在项目根目录执行，以下均不派发模型请求。公开审计可检查分组、计量、每份补丁的位图与晋级判断。--local 另需本机 artifacts/transfer45 的 403 项归档、原始文件、编译产物、运行环境和 Git 对象，按原始回执重建预测、修复、策略和评分。

```sh
python3.12 -B samples/auto-harness-live/audit_independent.py
python3.12 -B samples/auto-harness-live/diagnose_independent.py
python3.12 -B samples/auto-harness-live/audit_independent.py --local
```

## 全新实验

在独立的新工作区操作。不要覆盖原始回执或已冻结的 cli。新实验需使用新的报告目录或独立副本。seal 可能克隆缺少的仓库，两个 run 命令使用本机桌面配置，会发生模型费用。请求已派发却缺少响应时按中断记录，禁止自动重发。只有完成全部决策后才可执行 grade.py。

```sh
sample=samples/auto-harness-live
study="$sample/independent"
dotnet build "$sample" -c Release -o "$PWD/artifacts/transfer45/cli"
python3.12 -B "$study/contract.py" seal
python3.12 -B "$study/contract.py" run
python3.12 -B "$study/evolve45.py" seal
python3.12 -B "$study/evolve45.py" run
python3.12 -B "$study/grade.py" --record
python3.12 -B "$sample/audit_independent.py" --archive
python3.12 -B "$sample/diagnose_independent.py" --record
```

## SDK

[RepositoryHypotheses](../../../src/Dougong.Evolution/RepositoryRetention.cs) 只汇总宿主传入的规范化预测。Matches 表示符合推断，不能授权激活。RepositoryRetention.AdvanceAsync 需要宿主提供独立检查及真实重放回调，使用仓库、提交和契约摘要限定作用范围。缺失旧检查、检查失败或重放漂移时阻止替换。已通过的案例只在成本严格下降时替换，宿主负责持久化和证据真实性。

RepositoryTransferGate.Compare 接受同一计费单位的配对记录。开发仓库不得进入保留集，每仓库至少两轮，合并重复观测后计算无损胜出的单侧显著性，同时要求每轮胜出、每次原有通过保持、按成本计算的成功效率提高。应按预先确定的对照总数分别调用，任何一组失败均不晋级。见[测试](../../../tests/Dougong.Evolution.Tests/RepositoryRetentionTests.cs)。
