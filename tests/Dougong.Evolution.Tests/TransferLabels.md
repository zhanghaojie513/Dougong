# 跨仓库迁移标注

2026-12-28，项目用户在会话中确认了 [12 条迁移判断](TransferLabels.json)的分组。空集合查找位置返回 -1 的 4 项，以及负长度的两种斐波那契计算和负阶乘抛 ValueError 的 3 项为正例。空集合取首尾返回 None、允许负索引、允许负数求数位和与绝对值为 5 项负例。

上游维护者给出了测试或 doctest 的行为断言。模型据此编写简化的缺陷函数和问题描述，用户确认行为层面的适用性。未把测试中的简化代码当作真实上游补丁。搜索经验来自 TheAlgorithms/Python，目标为 pydash。负数经验来自 more-itertools，目标为 TheAlgorithms/Python。使用单条负数保护条件，未迁移零长度规则。等价来源仅在同一声明、相同约束和建议完全相同时合并。首次真实向量检查发现两条等价证据，故按契约判定命中，保留原始提交编号供复核。

这是开发验收集，覆盖两类行为。不能用于估计开放任务上的收益。SDK 不读取标签文件。默认测试使用等向量对照，真实语料检查通过下列命令运行。需要本地上游仓库、冻结批次、Swift 和 NaturalLanguage。

```sh
probe=$(mktemp -d)/vectors.json
python3.12 -B samples/auto-harness-live/check_transfer_labels.py artifacts/upstream/study-30 "$probe" &&
DOUGONG_TRANSFER_PROBE="$probe" dotnet test --project tests/Dougong.Evolution.Tests -c Release
```
