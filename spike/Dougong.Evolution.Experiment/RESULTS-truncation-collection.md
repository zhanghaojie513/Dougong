# 独立真实截断样本采集（2026-12-11）

本轮完成预先固定的 8 次真实任务执行并冻结全部证据。结果为 **2 份正常通过保护样本、6 份已提交但行为失败的记录、0 份新的合格截断失败**。冻结状态 `FrozenInsufficientIndependentFailures`；没有进入候选配对、保留验收、交付或隔离晋级，原质量和资源门槛未改变。

## 历史核查

全仓实际 transport 中发现 50 条 max_tokens：46 条不是实际任务试次（主要为输出限额构造检查），3 条实际任务后来已经提交，只有旧 v6 一条最终未提交。旧 v6 已参与恢复候选生成和回放，不能再充当新的独立验收失败。历史记录的路径、哈希与分类保存在本批 `historical-inventory.json`。

## 固定采集协议

目录：`artifacts/auto-harness-executable/sample-collection-1/`。

- 候选沿用并校验 recovery-proof-2 的可执行包哈希；在采集前固定，不调用建议生成器或修改候选。
- 固定 8 次顺序，每个既有开发题运行两次；所有结果保留，不按候选成绩选样或补跑覆盖。
- 开发分组为 workspace-gates/resource-base，检查点验证分组为 manifest-snapshot/terminal-margin。既有 SDK 原保留题不参与采集。
- Actor 固定 mimo-v2.6-flash、Anthropic、thinking disabled、原 8192 输出配置；每题仍为 420 秒、共享 12 请求、2 构建、2 公开检查，没有降低额度制造截断。
- 本次采集上限 2m tokens，为后续评测保留总 3m 上限中的剩余额度；实际用了 767199 tokens、65 次真实 HTTP 请求，无教师调用。
- 候选通过条件仍为开发质量增益至少 0.05、耗时比不超过 1.5、token 比不超过 1.25，并保持逐题质量和原通过检查不退步。货币价格未知，沿用已有 PLAN 计量。

新增采集 hook 在执行停止后保存精确代码快照、最终终止原因、原生终态、真实提交状态、精确用量和原剩余预算。hook 不改提示、工具权限或任务结果；独立行为验收仍使用原宿主检查器。

## 全部执行结果

| 顺序 | 任务 | 独立行为检查 | tokens | 分类 |
| --- | --- | --- | --- | --- |
| 1 | workspace-gates | 5/8 | 42638 | 已提交，行为失败 |
| 2 | resource-base | 4/7 | 217745 | 已提交，行为失败 |
| 3 | manifest-snapshot | 5/7 | 45528 | 已提交，行为失败 |
| 4 | terminal-margin | 6/7 | 139773 | 已提交，行为失败 |
| 5 | resource-base | 7/7 | 117260 | 正常保护样本，开发组 |
| 6 | workspace-gates | 0/8 | 110640 | 已提交，行为失败 |
| 7 | terminal-margin | 7/7 | 54995 | 正常保护样本，检查点验证组 |
| 8 | manifest-snapshot | 5/7 | 38620 | 已提交，行为失败 |

八次都有真实持久提交，最终模型终止原因均为 tool_use。没有把原生 Completed 当作成功；工具提交路径提前结束迭代时，NativeCompleted 保持 false。六份行为失败不能算成截断恢复失败，也不能归因于尚未执行的候选。

本轮两次重复的总通过为 2/8，显示上一轮单次 4/4 不足以证明基线稳定。这里仅记录波动，不据此宣称模型或某项策略导致退步。

## 冻结与只读复核

`frozen-manifest.json` 保存每次尝试、分组、分类／排除原因、模型配置文件、源文件、session、transport、提交及验收结果的哈希。冻结前核对了 submit_source 在真实 store 中的单调用声明、开始、成功完成及源哈希，逐 HTTP 复算精确用量。

冻结清单 SHA-256：`6C40905C6177294A95E7CF108C1BB5B7AFA0605BB415F796E93C916BB30F3A3C`。

```bash
python3 spike/Dougong.Evolution.Experiment/executable-harness/freeze_samples.py \
  artifacts/auto-harness-executable/sample-collection-1 --verify
python3 -m unittest discover \
  -s spike/Dougong.Evolution.Experiment/executable-harness -p 'test_*.py'
```

只读复核通过，输出 `verification.json`：开发组和检查点验证组各有 1 份正常保护、0 份独立截断失败。SDK 隔离库保持 Revision1、候选未执行、原保留集未 claim。125 项 SDK 测试及 4 项样本分类检查通过。新证据文本中没有发现凭证模式。

## 尚未满足的条件

缺口仍是两个分组中的独立真实截断失败，不能用六份普通修复失败、已恢复记录、旧 v6 训练检查点或构造输出限额测试填补。当前数据不支持有意义的截断恢复配对收益结论，因此没有执行以通过评测为前提的后续步骤。

后续应在真实长任务运行时继续使用已实现的检查点采集，积累自然发生的失败并另立批次；本批保持冻结。只有真实样本门槛满足后，才能按原配置配对并进入保留验收。正常保护样本已可复用作开发保护；若让未来生成器读取检查点验证组，则该组必须退出保留身份。
