# 第 21 批真实上游配对评测

2026-12-28，开发阶段未晋级。20 次请求没有 SSE 中断。开启经验侧没有检索到历史经验，无法把两侧差异归因于经验。

## 实跑配置

SDK 262af8e，Desktop 0c18ab9 的隔离 AgentHost 副本，沿用第 20 批单次提交适配和 glm-5.3-flash。新 SDK 对协调修复要求指定工具，拒绝无终止信号的调用，将具备完整用量与明确长度终止的空输出记为失败提交。未增加请求次数或输出上限。

[14 个目标](../../../samples/auto-harness-live/upstream/cases21.py)均为前 20 批没有使用过的修复提交，来自 keon/algorithms、mahmoud/boltons、more-itertools/more-itertools 和 jpvanhal/inflection。仓库与部分函数曾在历史批次出现。共 63 个输入，沿用原 23 条训练记录。每题独立进程，按奇偶交替顺序。没有补发、补分或发送第 11–14 题。

## 实跑结果

|开发集|关闭经验|开启经验|
|---|---:|---:|
|首次通过|7/10|6/10|
|完成行为评分|10/10|8/10|
|目标声明进入候选|9/10|9/10|
|经验命中|0|0|
|Token|14,902|16,286|
|宿主总秒数|84.44|89.52|

[逐题原始结果摘要](results.json)中第 3 题均误选 permutation_index，第 6 题均仅过 2/5。第 8 题开启侧工具参数为空，无法构成完整提交，第 9 题开启侧编辑跨越隐藏区间或声明。原始门禁因缺失有效 run.json 停止。8 对完整评分中开启侧仅第 5 题多通过，逐项无退步。两次拒绝计入总尝试和成本，不作为完整配对。资源比例分别为 1.093 和 1.060，满足上限，但开启侧未全过、总通过率下降 10 个百分点，且没有命中经验的新增通过。宿主仍报告 memory.jsonl 占用导致文件快照失败，已单独验证上游 Git 树和行为回执。

## 后续离线检查

在评测结束后，定位器增加对不可哈希对象相关操作的识别，检索器只在目标函数中核对首尾索引风险。第 21 批目标声明进入候选由 9/10 提至 10/10，第 5 题检索到 6563afdd 对应的空输入检查。第 20 批已调度的 6 题均命中目标声明，第 2 题检索到同一经验。未调用模型，不计入实跑分数。新的独立批次仍需验证泛化效果。

下列核验使用本机归档及上游 Git 对象。证据 ZIP 由 317 项文件及校验清单组成，未包含可用凭据配置文件。

```sh
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-21
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-21-evidence.zip 60cf04d6e4efe097533d375209e6092023bb6a51953c14a8f24ac74061d35a94
python3.12 -B samples/auto-harness-live/replay_symptom_locations.py artifacts/upstream/study-21
```
