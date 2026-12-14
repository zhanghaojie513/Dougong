# 真实历史任务接入 Evolution SDK

入口 `SdkHistoricalEvolution.cs` 将固定历史任务适配为 `ISkillTaskEvaluator`，由实际 `SkillEvolutionEngine` 调度裸模型、原版、候选、留出验收及自动 CAS 晋级。生成器是 SDK 的 `ChatSkillCandidateGenerator`，只接收开发失败。

四道开发题和两道保留题沿用 `corpus-next` 的冻结 catalog，未修改题目、历史代码、预期结果或划分。原 `corpus` 的最终留出继续封存。任务级保留题与每题内 public/acceptance 两种检查是不同的划分。

每次评测均新建真实 Agent、会话与代码目录。带 Skill 的任务用单次独立版本库导入指定快照并通过 `PinnedSkillSession.CreateTool()` 加载；这些 trial-only 激活与进化运行的 active pointer 完全分离。裸模型不注册 Skill 工具，也去掉目录和加载指令；其余代码工具、检查、模型和预算相同。

冻结为一轮、一次重复、至多十六次任务执行，生成器默认输出上限 4096；每次修复维持 180 秒、12 请求/轮、8192 输出上限，独立 build/公开验证各两次，原子编辑、语法保护与显式提交。提交后冻结代码并独立构建和运行 public/acceptance。已提交代码编译错误是可评分失败；未提交、请求取消、宿主超时和无效检查输出不算行为失败。

`artifacts/evolution-sdk/history/store` 是稳定隔离存储，所有运行共享同一个评测集 ID，不能通过换运行目录重置留出占用。晋级只会改变这个隔离库，不影响默认 SDK、现有研究候选或生产配置。目录隔离不是 OS 沙箱，执行代码仍使用本地账号权限；本实验限可信仓库代码。

## 已完成的首轮

见 [RESULTS-sdk-history.md](../RESULTS-sdk-history.md)。首轮在基线阶段返回 `IncompleteEvaluation`：裸模型资源键任务超时未提交，原版四题完整且整题通过三题。未生成候选，未评测或占用两道保留题，未晋级。不能据此声称新 Skill 有效，也不能把未完成任务当作失败来计算增益。

本轮方案禁止自适应补跑或改题。以下模型命令用于说明入口，不代表应重复运行已完成批次；新的模型批次应另行冻结协议并完整保留这次记录。

```bash
# 无模型：编译、核对历史来源、前后版本和工具边界。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- sdk-history-check

# 模型入口，读取既有授权 provider 配置；会消耗模型调用并可能晋级隔离库。
# 本轮已完成，不为填补未评分样本重复执行。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- sdk-history-run

# 无模型：重放检查本轮产物、真实加载版本、提交哈希和 SDK 决策。
python3 spike/Dougong.Evolution.Experiment/sdk-history/audit.py \
  artifacts/evolution-sdk/history/20261209-070033-run-f1daa7f0 --self-check
```

审计器仅接受这一轮冻结的 `IncompleteEvaluation` 结果，并测试拒绝四类伪造：偷偷激活、加入候选、把未完成改成已完成、把结果改成晋级。不能把这个审计器当成未来其他实验的通用效果判定器。


## 第二批已完成

用户授权先处理响应/提交问题再跑独立新批次后，新增 `sdk-history-v2-check` / `sdk-history-v2-run`，采用 [v2冻结协议](v2-plan.md)。实际十六次修复均明确提交、八次基线完整；生成并实测两版候选后均被拒绝，返回 `NoImprovement`，原版未变。不是第一次的补跑或成绩替换。见 [第二批结果](../RESULTS-sdk-history-v2.md)。本批已由一次性 claim 锁定，不能重复启动。

无模型重放：

```bash
python3 spike/Dougong.Evolution.Experiment/sdk-history/audit_v2.py \
  artifacts/evolution-sdk/history/20261209-073151-v2-run-51582c70
python3 spike/Dougong.Evolution.Experiment/sdk-history/check_audit_v2.py \
  artifacts/evolution-sdk/history/20261209-073151-v2-run-51582c70
```
