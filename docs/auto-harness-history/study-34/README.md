# 第 34 批真实模型三组消融

**未晋级。** 保持 `0.3.0-alpha.3`，未向模型发送保留集或迁移集，未激活策略。原始开发集关闭经验、仅摘要、完整策略首测分别通过 6、6、5 题；事后独立审计发现原始开发集含 6 道与第 1–15 批源码清单重复的上游提交，不能作为全新任务的泛化证据。在独立工作树补跑 6 道全历史去重替补题后，事后敏感性分析（不用于晋级）三组分别通过 8、6、6 题。独立约定诊断三组首测分别通过 0/8、5/8、8/8 题。

## 本批改动与离线复测

- 接续[声明行为保护改造](../declaration-protection.md)，SDK 保持 `3b3ec16`（仅在隔离 AgentHost 副本中保留 `DOUGONG_ABLATION_ARM != "summary"` 单行构造器转发开关），不按历史题调整策略。
- 实跑前独立工作树全量离线复测通过：Evolution 702/702、Kernel 198/198、Python 9/9。8 个新约定场景的确定性客户端三组分别通过 4、8、8 个。
- 原始 14 题共冻结 56 项声明绑定非目标检查（开发集 10 题占 42 项，单题 0–12 项），6 道替补题共冻结 16 项（单题 0–4 项）。每题包含 2 个缺陷输入、2 个正常输入、1 个独立兼容样例及全部所需非目标声明的行为基线，并完成破坏性对照与协议检查。

[原始任务清单](../../../samples/auto-harness-live/upstream/cases34.py)来自 TheAlgorithms/Python、keon/algorithms、pydash、more-itertools。[适用性标注](../../../samples/auto-harness-live/upstream/coverage34.json)依据上游行为整理，未经独立人工复核，并新增训练历史中已有的“空集合返回 `[]`”契约。预标覆盖为开发集 5/10、保留集 1/2、迁移集 1/2；原始批实际命中 2、0、0 题，替补后实际命中 1、0、0 题，对照题均无误注入。

## 历史去重漏洞与事后替补说明

独立审计发现 [verify_upstream_sources.py](../../../samples/auto-harness-live/verify_upstream_sources.py) 仅扫描本机留存的 `artifacts/upstream/study-*/reference.json`，遗漏了早期本机产物已清理的源码清单，导致原始开发集混入 6 个已用提交：`issue-1`（`stalin_sort`，第 1 批）、`issue-2`（`interpolation_search`，第 13 批）、`issue-4`（`continued_fraction`，第 6–9 批）、`issue-8`（`num_digits`，第 15 批）、`issue-9`（`replace`，第 14 批）、`issue-10`（`find_max`，第 5 批）。

已新增 [audit_cohort_history.py](../../../samples/auto-harness-live/audit_cohort_history.py) 直接核对第 1 至 N-1 批源码清单与训练历史。原始 30 次已派发回执完整保留不改写；另在独立分支 `study-34-supplement` 冻结 6 道通过全历史去重校验（零重复）的替补任务，仅对 6 道新题派发 18 次，未重复的 4 道开发题沿用原回执，由 [summarize_disjoint.py](../../../samples/auto-harness-live/summarize_disjoint.py) 生成事后去重视图。替补结果仅用于新题分析，不授权保留集评测，也不用于追溯晋级。

## 正式开发集（原始冻结）

使用隔离 AgentHost、glm-5.3-flash、Anthropic 协议和 NaturalLanguage.en.1。三组共用同一份二进制，关闭组另设 `reuse=false`。六种顺序轮换，独立工作区，一次请求，失败不补发。耗时包含进程启动和退出。

| [冻结成绩](results.json) | 派发 | 行为评分 | 首测通过 | Token | 秒 |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 10 | 8 | 6 | 28,277 | 131.91 |
| 仅摘要 | 10 | 10 | 6 | 25,454 | 96.00 |
| 完整策略 | 10 | 8 | 5 | 24,422 | 79.45 |

原门槛要求完整配对、候选全过、基线至少失败 3 题、质量增益至少 0.05、逐项零退步、耗时比不超过 1.5、Token 比不超过 1.25。摘要对关闭 8 组完整配对（0 胜 1 负 2 处退步）、策略对关闭 6 组完整配对（0 胜 1 负 2 处退步）、策略对摘要 8 组完整配对（0 胜 1 负 2 处退步，耗时少 17.25%，Token 少 4.05%），三组均不满足晋级条件。

- **声明保护首次在真实任务中拦截非目标回归。** `issue-8`（`num_digits`）正确目标未进入候选，策略组修改了 `decimal_to_binary_util`（对字符串参数调用 `abs`），在目标评分前被 `candidate-nontarget-preserve-2` 捕获 `TypeError` 并拒绝批准（`Non-target behavior regression detected; no patch approved.`）。原始开发集共记录 229 份声明保护回执，26 份进入行为评分的补丁全部通过冻结保护检查。
- **经验命中与参数误选。** 仅 `issue-1`（`stalin_sort`）和 `issue-5`（`modular_division`）提示随经验变化。`issue-1` 三组均通过，策略组自行写出与建议完全一致的补丁（`exact=true`，未调用 `apply_strategy`）。`issue-5` 正确命中负值抛 `ValueError` 经验并绑定到 `modular_division(a, b, n)`，但策略生成器选错参数（建议检查 `b < 0` 而非除数 `a < 0`），策略组照搬 `if b < 0` 未通过，关闭组和摘要组检查 `n < 0` 同样未通过。
- **其余 3 道预标适用题未命中。** `issue-3`（`sorted_last_index_of`）因候选并列报 `ambiguous-tie`；`issue-7`（`linear_search`）定位正确且向量相似度 0.643 高于阈值 0.622，但因 `contract-mismatch` 被拒；`issue-9`（`replace`）被定位规则误判为 `sliding_window`。
- **其他非评分失败。** 关闭组 `issue-9` 语法预检失败、`issue-10` 嵌套非法；策略组 `issue-6` 报 `Statement header has no body.`。`issue-6` 摘要组与 `issue-7` 策略组均在三组提示相同的条件下出现实现失误。

## 事后全历史去重分析（不用于晋级）

6 道全历史去重替补题（`binary_search`、`pad_start`、`chunk`、`strip_tags`、`is_prime`、`starts_with`，详见[替补成绩](supplement.json)）共派发 18 次、收集 72 份声明保护回执，三组首测分别通过 5/6、4/6、5/6（`strip_tags` 摘要正则失败，`is_prime` 三组均被拒）。与原始批未重复的 4 题（`issue-3, 5, 6, 7`）合并形成 10 题事后去重视图（148 份保护回执，`promotionAllowed: false`）：

| [事后去重视图](disjoint.json) | 派发 | 行为评分 | 首测通过 | Token | 秒 |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 10 | 9 | 8 | 25,895 | 97.15 |
| 仅摘要 | 10 | 9 | 6 | 25,725 | 87.35 |
| 完整策略 | 10 | 8 | 6 | 25,502 | 82.04 |

去重分析暴露出两项明确的架构缺陷：

- **词法误定位叠加单声明锁死，直接拦截正确补丁。** 替补 `issue-9`（`is_prime`）中，正确目标 `Python/maths/prime_check.py::is_prime` 在检索候选中排第 1，但定位策略因词法命中 `check` 与 `integer`（`nameHits=2, nameFullCoverage=true`）将唯一编辑目标锁死为 `Python/matrix/matrix_operation.py::_check_not_integer`（`policy-single-target`）。随后摘要组与策略组模型均正确修改了 `prime_check.py:35-37`，却因不在允许声明内而被宿主拒绝。同类的 `policy-single-target` 误锁定也出现在原始 `issue-9`（锁死 `sliding_window`）。
- **契约误拒导致有效经验暴露仍接近零。** 去重后的 10 题开发集中，5 道预标适用题仅 `issue-5` 实际注入经验（且参数选错），6 道新替补题无一触发经验注入（`changedPrompt.n = 0`）。`empty-search` 类两道正确定位的任务（`linear_search` 与替补 `binary_search`）对目标见证 `13f71409` 的相似度均高于阈值（0.643 > 0.622、0.584 > 0.582），却均在 `contract-mismatch` 阶段被拒。

## 独立约定诊断

[诊断成绩](diagnostic.json)使用同一真实模型和隔离宿主。四个合成函数各有两种相反的项目历史约定，交换约定和隐藏预期，保持源码、问题及关闭组提示不变。诊断不计入正式晋级。

| 组别 | 行为评分 | 首测通过 | 计量回执 | 已知 Token | 秒 |
|---|---:|---:|---:|---:|---:|
| 关闭经验 | 5 | 0/8 | 7/8 | 7,159 | 56.01 |
| 仅摘要 | 5 | 5/8 | 7/8 | 6,942 | 102.57 |
| 完整策略 | 8 | 8/8 | 8/8 | 8,401 | 53.97 |

完整策略首测 8/8 全通过，较摘要多过 3 题。策略组有 7 次主动调用 `apply_strategy`，8 次最终编辑全部与建议一致（`terminal_cost-0` 由模型自行写出相同编辑）。在双方均进入评分的 5 题中全部打平，其中 3 题补丁哈希完全相同（`first_offset-1`、`pack_rows-0`、`terminal_cost-0`）。

摘要组 3 次未评分：`double_quota-0` 流式传输中断（`transport_ResponseEnded`，639 个载荷，耗时 49.70 秒，无计量回执）、`pack_rows-1` 嵌套非法、`terminal_cost-1` 冒烟预检失败。关闭组 3 次未评分：`first_offset-0` 嵌套非法、`first_offset-1` 握手中断（`http_SecureConnectionError`，0 个载荷，无计量回执）、`terminal_cost-0` 插入重复锚点。两处缺失计量按原规则保留 `tokens: null`，未补发。诊断继续支持“在定位准确且契约明确时，完整策略与直接编译稳定生效”，但真实仓库集因定位误锁、契约误拒和参数误选，尚无泛化收益证据。

## 复核

三个集合共 72 个互不相同的派发编号（原始开发集 30、全历史去重替补 18、独立诊断 24）和 70 份完整计量回执，未补发。三个本地证据归档均已逐文件校验通过：原始集 926 个文件、替补集 973 个文件、独立诊断 562 个文件。以下命令依赖本机冻结输入和隔离宿主。

```sh
DOUGONG_STUDY=34 python3.12 -B samples/auto-harness-live/score_ablation.py
DOUGONG_STUDY=34 python3.12 -B samples/auto-harness-live/score_ablation.py diagnostic
python3.12 -B samples/auto-harness-live/summarize_disjoint.py
```

| 本地证据 | SHA-256 |
|---|---|
| study-34/seal.json | `9167314eeb3e811d33b2ddf89f3f512cfc9418456fddd02dea5ef1dd239b1e3e` |
| study-34/results-evidence.zip | `f5a67282d6ccfb7ed973da8365c013cb792e972d35f9c13d2ffb42969f6e93dd` |
| study-34-supplement/seal.json | `9cfedc0ad5014629810433a9589c1e6782471b830e842223980745ad0b9b472a` |
| study-34/supplement-evidence.zip | `25d74b72c06bad0f082a9e79a4ea122a22db302b1bbf0ce6cbc40a4dacf61787` |
| ablation34/diagnostic.json | `97e6510422f91f2b022949de942581736b61de241ef47a7e7d7735791d3d1e47` |
| ablation34/diagnostic-evidence.zip | `5d392182a7c3be260a84d8c39188f5d71a1935458d1761e02b9ff4ccd1fd48fa` |
