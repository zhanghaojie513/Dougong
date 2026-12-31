# 第 40 批 · 从冷启动修复到跨仓迁移

**结论**　模型在 5 个仓库采用了从同一份成功修复提取的条件判断，5 题都通过。第二轮完整策略与关闭经验均为 7/12，未达到晋级条件。该结果支持受限的经验迁移，尚不能证明稳定的自主进化。

## 真实模型首测

使用 Desktop AgentHost 和 Anthropic 协议调用 `glm-5.3-flash`。两道训练题只跑一次，均在无经验时通过，共用 11,961 tokens 和 9.49 秒。随后冻结经验，三组在同一轮用同一 SDK 和源码，按题轮换顺序，每组每题仅一次。拒绝、预检失败、中断均计入分母。

| 样本 | 关闭经验 | 仅摘要 | 完整策略 | 完整组生成建议 |
| --- | ---: | ---: | ---: | ---: |
| [首轮开发](initial.json) | 3/10 | 3/10 | 4/10 | 0 |
| [复验开发](replication.json) | 5/10 | 8/10 | 5/10 | 3 |
| 复验新增 lark、petl | 2/2 | 1/2 | 2/2 | 2 |
| 复验合计 | 7/12 | 9/12 | 7/12 | 5 |

14 个不同的 Python 仓库中，python-dotenv、schedule 只用于学习。首轮开发题经人工诊断后重复使用，pycparser 在复验时增加了 Enum 输入。只有最后两题此前未参与开发评测。不能把两轮开发成绩相加或把差值归因于代码修改。

- 目标声明进入开发候选集的题数从 8 增至 10，复验 9 题排第一。新增两题均排第一。定位命中按路径和声明名计算，区别于 JSON 中的经验候选命中。
- 首轮 python-dotenv 补丁重复写了相邻的 `return self._dict`，提取器拒绝整份证据。人工修改规则后，仅允许忽略与紧邻上下文逐字一致的重复返回。迁移时只把 `if x:` 改为 `if x is not None:`。schedule 的经验没有迁移。
- hpack、loguru、isort、lark、petl 均由模型显式调用 `apply_strategy`，精确采用且通过，三组在这 5 题分别通过 3、4、5 题。任务由人工挑选，同类症状使用相近英文措辞，不能外推到任意自然语言或跨函数修复。
- 其余 7 题三组提示摘要哈希逐题相同，通过数为 4、5、2。复验开发集三组分别有 7、10、5 题进入评分，关闭与完整共同进入评分的只有 3 题，均打平。完整组在 backoff、tomli-w、simplejson 的语句嵌套被拒，parse 越过编辑边界，pycparser 未过烟测。仍需解决一般迭代器、集合操作和多处联动修改。
- 复验开发三组分别消耗 52,638、52,592、51,576 tokens，用时 98.16、97.05、79.36 秒。新增两题分别为 13,779、13,572、13,699 tokens 和 14.32、13.50、16.39 秒。部分运行时段重叠，拒绝也会缩短耗时。两轮 68 次派发仅 67 份用量，首轮 hpack 完整组流中断，缺预算回执和用量。PLAN 无实际金额。两轮开发均为 `eligible=false`，未激活策略。

## 证据与复核

[任务清单](../../../samples/auto-harness-live/transfer/tasks.py)固定上游修复提交。用父提交复现缺陷，用修复后的真实代码生成行为答案。部分检查调用库内部接口，isort、petl 补齐缺失的版本元数据。macOS 沙箱执行输入，宿主在外部比较结果。非目标保护使用共享烟测和各声明 AST 不变检查，未为每个声明独立编写行为测试。

实测期间由 Python 核验并提取经验。最终 SDK 增加 `RepositoryRepair.LearnFromColdRun` 和 `repository-learn`，并收窄模块定位规则。最终版离线重读两份回执得到一致经验，12 题预览一致，5 个建议隔离执行均达到 `ReviewReady`，共通过 76 份前后保护检查。该复核没有再次请求模型，不计入实测成绩。

[审计脚本](../../../samples/auto-harness-live/transfer/audit40.py)从仓库根目录运行。需要本机 `artifacts/transfer40/receipts.zip` 和其下一级 `replication/receipts.zip`。原件含本地路径和二进制，仓库仅保存[摘要](receipts.json)和逐题成绩。脚本校验归档和冻结文件，重算逐题回执、输入一致性、汇总及派发去重。

```sh
python3.12 -B samples/auto-harness-live/transfer/audit40.py
```

## 重新实验

[运行器](../../../samples/auto-harness-live/transfer/run.py)使用新的空目录，默认 `artifacts/transfer-next`。需 macOS、Swift、Python 3.12、uv、.NET 11 和已还原依赖的第 39 批 Desktop 宿主副本。可用 `DOUGONG_TRANSFER_HOST` 指定该宿主源码根，用 `DOUGONG_TRANSFER_ROOT` 指定独立实验目录。先审查上游代码及检查脚本，再准备和冻结。

```sh
study=samples/auto-harness-live/transfer
bash "$study/host.sh"
python3.12 -B "$study/prepare.py"
python3.12 -B "$study/run.py" seal
```

配置好本机 Desktop 模型后，`python3.12 -B "$study/run.py" run` 会真实消耗模型额度。完成后用 `python3.12 -B "$study/run.py" audit` 核对本次实验。再次运行相同任务只算复现。要判断泛化收益，还需要冻结未参与调试的新题和多次独立重复。
