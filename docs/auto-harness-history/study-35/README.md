# 第 35 批真实模型三组消融

**未晋级。** 保持 `0.3.0-alpha.3`，未向模型发送保留集或迁移集，未激活策略。全历史去重开发集（10 题）关闭经验、仅摘要、完整策略首测分别通过 6、8、7 题，但三组均未满足完整配对与全通过晋级门槛，且两条经验曝光题（`issue-1`、`issue-5`）在关闭经验组均已通过（`changedPrompt` 胜场为 0）。独立反事实约定诊断三组首测分别通过 0/8、2/8、7/8 题。

## 本批改动与离线复测

- 接续第 34 批后的三项架构改造（提交 `961629a`）与独立盲审对抗修复（提交 `63cce98`），SDK 保持 `63cce98` 不变（仅在隔离 AgentHost 副本 `/private/tmp/dg35.jr3cpxj4` 中保留 `DOUGONG_ABLATION_ARM != "summary"` 单行构造器转发开关），未按本批或历史题调参。
- 实跑前独立盲审签收全量回归通过：Evolution 753/753、Kernel 198/198、Python 18/18（含全历史去重对抗集）。第 35 批 8 个全新合成约定场景（`lead_value`、`last_gap`、`blank_cells`、`triple_step` 各一对相反约定）的确定性离线探针三组分别通过 4、8、8 个。
- 本批首次在封存前置门禁中启用 [audit_cohort_history.py](../../../samples/auto-harness-live/audit_cohort_history.py) 全历史去重校验，并在发包前实际拦截了 2 道曾在第 18 批 6 位短哈希中出现过的候选提交（`a31094`、`f0d787`），替换后 14 题对第 1–34 批及第 34 批替补集实现零重复。
- 14 题共冻结 55 项声明绑定非目标检查（开发集 10 题占 44 项，单题 0–7 项，详见 [protection35.json](../../../samples/auto-harness-live/upstream/protection35.json)），全部完成基线复现、破坏性对照、语法/冒烟预检及协议校验。

[任务清单](../../../samples/auto-harness-live/upstream/cases35.py)覆盖 6 个上游 Python 仓库（`pydash`、`Python`、`keon`、`boltons`、`toolz`、`more-itertools`）。[适用性标注](../../../samples/auto-harness-live/upstream/coverage35.json)预标覆盖为开发集 5/10、保留集 1/2、迁移集 1/2；离线预览实际命中 2、0、0 题（`issue-1` 命中负值抛 `ValueError`、`issue-5` 命中空集合返回 `[]`），全部 7 道对照题零误注入。

## 正式开发集（全历史去重）

使用隔离 AgentHost、glm-5.3-flash、Anthropic 协议和 NaturalLanguage.en.1。三组共用同一份二进制，关闭组另设 `reuse=false`。六种顺序轮换，独立工作区，一次请求，失败不补发。耗时包含进程启动和退出。

| [冻结成绩](results.json) | 派发 | 行为评分 | 首测通过 | 计量回执 | Token | 秒 |
|---|---:|---:|---:|---:|---:|---:|
| 关闭经验 | 10 | 7 | 6 | 10/10 | 29,935 | 86.46 |
| 仅摘要 | 10 | 9 | 8 | 10/10 | 29,887 | 89.74 |
| 完整策略 | 10 | 9 | 7 | 10/10 | 31,079 | 86.15 |

原门槛要求完整配对（10/10）、候选全过（10/10）、基线至少失败 3 题、质量增益至少 0.05、逐项零退步、耗时比不超过 1.5、Token 比不超过 1.25。三组均不满足完整配对与全通过条件（`eligible: false`）：

- **三项架构改造在真实请求中按预期生效：**
  - **宿主直编策略采纳：** `issue-5`（`Python/sorts/pigeon_sort.py::pigeon_sort`）命中空集合返回 `[]` 经验，完整策略组主动提交 `op=apply_strategy`（`strategyOperation=true, exact=true`），一次性通过行为测试与全部 12 份声明保护回执。
  - **多参数保守门禁零误绑：** `issue-1`（`pydash/src/pydash/numerical.py::moving_mean`）命中负值抛 `ValueError` 经验，但因参数类型为 `t.SupportsInt` 而非基本数值标注，宿主保守退回摘要建议未误绑 `array`，三组均顺利通过。
  - **`single-choice` 边界与声明保护拦截：** 除 `issue-1`（`sole-site`）外，`issue-2` 至 `issue-10` 全部以 `single-choice` 运行，共收集 233 份声明保护回执。`issue-7`（`toolz/sandbox/core.py::unzip`）关闭组尝试跨声明修改被宿主直接拦截（`Select exactly one declaration.`）；`issue-6`（`sum_of_digits_recursion` 未入候选）关闭组与摘要组误改 `harshad_numbers.py::sum_of_digits`，均在评分前被 `candidate-nontarget-preserve-3` 捕获并拒绝批准（`Non-target behavior regression detected; no patch approved.`）。
- **有效增益尚未在真实仓库集显现：**
  - 仅 `issue-1` 与 `issue-5` 发生提示变化（`changedPrompt.n = 2`），且关闭经验组在这两题上均已通过（`changedPrompt.wins = 0`）。摘要组（8/10）与完整策略组（7/10）相对关闭组（6/10）的通过数差完全来自无经验注入题上的模型采样波动（`issue-3` 关闭组冒烟失败、完整策略组报 `Conflicting statement edits.`；`issue-7` 关闭组跨声明被拒）。
  - `issue-2`（`boltons/strutils.py::bytes2human`）三组均未通过：目标函数依赖模块级常量 `_SIZE_RANGES`（单字母单位 `'Y'`），因展示窗口未包含模块顶层常量定义，三组均误写为 `'YB'` 或 `' YB'`。
  - 其余预标适用题未命中经验暴露两项明确架构瓶颈：① `RepositorySemanticIndex.RankSites` 在遇到缩进的 `def` 时即截断函数体，导致类定义（`issue-13` `Bits.__init__`）与含嵌套 `def` 的函数（`issue-11` `set_partitions`）被截断无法匹配契约；② 单词/复合词 API（`iterintersperse`、`unzip`、`pythagoras`）在自然语言症状描述下难以触发 `RepositoryTargetPolicy` 的词元命中。

## 独立约定诊断

[诊断成绩](diagnostic.json)使用同一真实模型和隔离宿主。四个全新合成函数（`lead_value`、`last_gap`、`blank_cells`、`triple_step`）各有两种相反的项目历史约定，交换约定和隐藏预期，保持源码、问题及关闭组提示不变。诊断不计入正式晋级。

| 组别 | 行为评分 | 首测通过 | 计量回执 | Token | 秒 |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 7 | 0/8 | 8/8 | 8,219 | 50.27 |
| 仅摘要 | 2 | 2/8 | 8/8 | 8,037 | 37.30 |
| 完整策略 | 7 | 7/8 | 8/8 | 8,416 | 30.26 |

完整策略首测 **7/8** 通过（耗时较关闭组减少 **39.8%**、较摘要组减少 **18.9%**，Token 仅增 **2.4%**），较摘要组（2/8）多过 **5 题**：

- 策略组 7 份通过补丁全部与宿主建议完全一致（`exact=true`），其中 3 题主动调用 `op=apply_strategy`（`last_gap-0`、`lead_value-0`、`triple_step-0`），4 题模型按建议写出完全一致的 `insert`；仅 `blank_cells-1` 因模型自行手写 `insert` 触发 `Invalid statement nesting.`。
- 摘要组虽已获知正确契约，但手写 `units-v3` 语句编辑时 6/8 次在协议层失败：`Invalid statement nesting.` 4 次（`blank_cells-1`、`last_gap-0`、`lead_value-0`、`lead_value-1`）、`Incompatible insertion.` 1 次（`last_gap-1`）、`Ambiguous entry signature.` 1 次（`triple_step-0`）。
- 诊断结果再次确认：一旦经验命中且宿主能够给出结构化 `apply_strategy` 锚点，完整策略在真实小模型（`glm-5.3-flash`）上能显著消除手写编辑的嵌套/格式错误并大幅降低耗时；当前阻碍真实仓库晋级的核心瓶颈在于真实仓库的经验有效命中率与模块上下文可见性。

## 复核

两个集合共 **54 个互不相同的派发编号**（开发集 30、独立诊断 24）与 **54/54 份完整计量回执**，零宿主错误、零重试。两份本地证据归档均已逐文件校验通过：开发集 931 个文件、独立诊断 545 个文件。以下命令依赖本机冻结输入和隔离宿主。

```sh
DOUGONG_STUDY=35 python3.12 -B samples/auto-harness-live/score_ablation.py
DOUGONG_STUDY=35 python3.12 -B samples/auto-harness-live/score_ablation.py diagnostic
```

| 本地证据 | SHA-256 |
|---|---|
| study-35/seal.json | `fbe577f430b3da11222eda581cef752f68fed0d583f70f49e4f49b6fdfaadafa` |
| study-35/results-evidence.zip | `f6b0f07ab88ea0d2305b459125021f309ad003d83ff19f2bf6d23e048d01edd4` |
| ablation35/diagnostic.json | `280438dc6406ac17c71053c4b0a7fdea7d0e9050dc71fb073275611a6d8443b8` |
| ablation35/diagnostic-evidence.zip | `1651d9f941a1a3f324497c0f7599424a9903acad98c303f88a424c8dab16ce5a` |
