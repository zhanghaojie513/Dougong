# 第 36 批真实模型三组消融

**未晋级，保持 `0.3.0-alpha.3`。** [开发集成绩](results.json)中，摘要组和完整策略组各比关闭组多通过两题。两组与关闭组分别只有 3 题和 4 题能配对评分，配对胜负均为零，且没有提示发生变化的有效配对。不能据此确认经验收益。未激活策略，未向模型发送保留集或迁移集。

| 组别 | 行为评分 | 首测通过 | 计量回执 | Token | 耗时（秒） |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 4/10 | 3/10 | 10/10 | 50,051 | 118.07 |
| 仅摘要 | 5/10 | 5/10 | 10/10 | 52,135 | 154.43 |
| 完整策略 | 6/10 | 5/10 | 10/10 | 52,200 | 188.08 |

30 次请求全部取得计量回执，共收集 130 份声明保护回执。三组两两比较均未通过完整配对和候选全通过门槛。完整策略组耗时为关闭组的 1.59 倍，也超过 1.5 倍上限。没有请求使用 `apply_strategy`。

## 评测范围

本批使用 `a819856` 的 Evolution 源码。隔离宿主只改动 `RepositoryRepair` 的构造器转发，根据 `DOUGONG_ABLATION_ARM` 在摘要组禁用策略。关闭组使用 `reuse=false`。三组共享 AgentHost 二进制、glm-5.3-flash、Anthropic 协议和 NaturalLanguage.en.1。按六种顺序轮换，每次请求在独立工作区执行，失败不补发。耗时包括宿主启动与退出。

[14 道题](../../../samples/auto-harness-live/upstream/cases36.py)来自 NetworkX、funcy、cachetools、mpmath 和 pydash。修复提交对第 1–35 批及第 34 批替补集无重叠。两道 cachetools 题涉及同一类的不同方法，因此提交去重不能解释为 API 互斥。离线检查复现全部基线、语法和冒烟测试，并通过 [62 项声明保护](../../../samples/auto-harness-live/upstream/protection36.json)的干净基线和破坏性对照。开发集占 45 项。

[预标覆盖](../../../samples/auto-harness-live/upstream/coverage36.json)为开发集 5/10、保留集 1/2、迁移集 1/2。七道覆盖题全部涉及负值抛出 ValueError，本批无法衡量空输入契约的迁移。开发集仅 issue-1 召回，保留集无召回，迁移集仅 issue-13 召回。七道对照题均未注入。issue-13 的离线建议指向 MatrixMethods，实际修复位于 _matrix，因此不能把这次检索记作定位成功。

## 开发集分析

- **经验曝光与计分**。issue-1 的关闭组因 `Invalid statement nesting.` 未进入行为评分。摘要组和完整策略组都在环形梯形图构造前插入了长度小于 2 的检查，通过全部行为用例。两组均无可直接应用的策略建议。该题影响首测通过数，但缺少关闭组行为结果，不能计入配对胜场。
- **构造函数编辑**。issue-3 三组都写出了负容量检查。关闭组和摘要组重写构造函数签名，触发 `Ambiguous entry signature.`。完整策略组只插入检查并通过。本题三组的提示相同。
- **单目标锁定**。issue-6 三组尝试修改上游修复所在的 `_cut_iter` 第 367 行，宿主只允许修改外层 `chunks`。issue-7 把流体社区检测锁定为聚类系数函数 `clustering`，关闭组对 `asyn_fluidc` 的修改被拒。两题都需要检查定位策略如何处理公共入口与实现函数，以及相近术语。
- **候选缺失**。issue-8 的五个候选为 `rounder`、`number_format`、`to_integer`、`chop_right`、`ceil`，遗漏上游修复的 `is_nan`。即使放开单目标限制，仍需改善缩写词召回。
- **同一调用链的重复失误**。issue-9 也锁定为 `chunks`，关闭组和完整策略组对 `_cut` 的修改被拒。它与 issue-6 来自 funcy 的不同提交，共用同一调用链。issue-10 只有摘要组通过，关闭组语法预检失败，完整策略组冒烟测试失败。

## 独立约定诊断

[诊断成绩](diagnostic.json)来自四对相反约定，分别使用 `end_score`、`fill_bins`、`initial_fee` 和 `quad_rate`。每对保持源码、问题和关闭组提示相同，交换项目历史和隐藏预期。确定性离线探针依次通过 4、8、8 题。真实模型诊断单独计分，不用于晋级。

| 组别 | 行为评分 | 首测通过 | 计量回执 | Token | 耗时（秒） |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 5/8 | 0/8 | 8/8 | 8,143 | 53.15 |
| 仅摘要 | 4/8 | 4/8 | 8/8 | 8,503 | 51.41 |
| 完整策略 | 7/8 | 7/8 | 8/8 | 8,458 | 44.72 |

完整策略组 7 个通过场景的编辑均与建议完全一致，其中 3 个显式调用 `apply_strategy`。唯一失败的 initial_fee-1 因语句嵌套无效被拒。摘要组有 3 次嵌套错误和 1 次提交格式错误。关闭组获得行为评分的 5 个场景均保留了正常输入行为，但未满足隐藏边界约定。这些结果只说明给定相反项目约定时的执行表现，不能证明真实仓库中的目标定位或经验召回有效。

## 复核与后续

优先用跨仓库样例复测公共入口与内部实现冲突时的单目标锁定。应分别统计实际修复声明是否进入候选、是否允许编辑、是否产生可评分补丁，然后再比较经验收益。

在保留原隔离宿主和原始回执的工作区中运行以下只读评分命令。

```sh
DOUGONG_STUDY=36 python3.12 -B samples/auto-harness-live/score_ablation.py
DOUGONG_STUDY=36 python3.12 -B samples/auto-harness-live/score_ablation.py diagnostic
```

| 本地证据 | SHA-256 |
|---|---|
| study-36/seal.json | `d20511728302a12252acb246922799cc6f9bf051dab3455eae82040fb629c3df` |
| study-36/results-evidence.zip | `464bedab43f09760cfd9b4718237c8c16e12aa4788ddc8f6d7fc24f2a4f1684a` |
| ablation36/diagnostic.json | `a656ae609c1a588bd6f8158a3f3e3efd0a698de489158f536cccd18792bd2ac4` |
| ablation36/diagnostic-evidence.zip | `c0053cc461cd44c38bb47cfcc2646503ace560e81cdcdecddea2c7b55947937b` |
