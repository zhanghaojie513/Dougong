# 第 29 批真实上游配对评测

**未晋级。** 10 道开发题中只有第 1、5、9 题双侧完成行为评分，均为平局。开启侧没有采用任何历史经验，无法估计经验收益。第 11–14 题未发送，未激活策略。

## 评测设置

实跑提交 `3d68539`，隔离 AgentHost，glm-5.3-flash，NaturalLanguage.en.1，23 条历史经验。采用 [pydash 与 w3lib 的 14 个修复](../../../samples/auto-harness-live/upstream/cases29.py)，与训练和此前批次去重。pydash 依赖 typing_extensions 4.15.0，放在 artifacts/upstream/deps29 并校验文件哈希。交替执行顺序，每侧仅一次提交，双侧预算相同。

blocks-v1 使用原始行标识和可选的闭区间终点，宿主统一添加锚点缩进并拒绝重叠或跨隐藏行的操作。经验检索在单个候选声明内核对条件与操作。[独立验收集](../../../tests/Dougong.Evolution.Tests/RepositoryBlockAcceptanceTests.cs)覆盖隐藏行、相对缩进、冲突、条件分句和伪调用。启动前 Evolution 578 项、Kernel 198 项和 Python 3 项测试通过。14 个干净副本复现基线，正常样例通过，语法和行为破坏对照均被拒，双侧就绪检查通过。

## 实跑结果

| 指标 | 关闭经验 | 开启经验 |
|---|---:|---:|
| 整题通过 / 尝试 | 4/10 | 5/10 |
| 完成行为评分 | 4 | 8 |
| 提交被拒 | 4 | 1 |
| 预检失败 | 2 | 1 |
| 目标声明在 sites 中 | 8/10 | 8/10 |
| 采用经验 | 0 | 0 |
| Token | 57,919 | 53,140 |
| 耗时（秒） | 175.81 | 142.41 |

[逐题回执摘要](results.json)中，关闭侧第 4、6、8 题起始缩进不明确，第 10 题输出截断，第 2、7 题未保留正常行为。开启侧第 3 题并列语句缩进错误，第 10 题替换区间不连续，第 2、4、8 题只通过正常输入。第 1、4 题未直接选中目标声明，第 1 题通过同文件扩展范围编辑了正确函数。未评分项不计配对胜负。

下一步可独立验证用结构化语句序列表示同级与嵌套关系，并用已标注的跨仓库正负例区分经验库缺少适用样本与检索漏召回。不同批次题目不同，不能直接归因于本次改动。

## 复核

20 次唯一调用，380 个归档文件通过审计。批次 SHA-256 为 `49b7c341f2e982095c5d7051c2edf479141a216938770b3170eb099cab55581b`。以下命令依赖本机冻结副本和证据包。

```sh
python3.12 -B samples/auto-harness-live/check_paired.py artifacts/upstream/study-29 bfaace2eb6e396a628c960a9ef20c02b28d3ad4ec2c53d73ba8a069408837ad3
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-29-evidence.zip 5a68be7e410e50c77d473d7bc305399b0b254bc44999c1963b1163a871eafb13
```
