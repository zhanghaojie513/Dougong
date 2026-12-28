# 第 24 批真实上游配对评测

开发阶段未晋级。第 8 题关闭经验侧在约 300 秒时遇到 HttpIOException，缺失用量和流终止信息。调度按原规则停止。共发出 16 次请求，没有补发、补分或发送第 9–14 题。

## 启动前

实跑 SDK 为 bc19cc1，沿用第 23 批隔离 AgentHost 和 glm-5.3-flash。训练集仍为原 23 条经验。[14 个冻结修复](../../../samples/auto-harness-live/upstream/cases24.py)来自 python-humanize/humanize 和 pytoolz/toolz，修复提交与前 23 批去重。不同提交可能涉及同一函数。每题按奇偶交替两侧次序，每侧单次提交。

启动前 701 项测试通过。第 20–23 批 36 道已发送开发题的前三候选均包含目标声明，第 23 批经验检索离线命中 4/10。第 23 批第 1、3、5 题的手写补丁经提交协议和行为验证通过 10/10 项。手写补丁仅用于验证编辑路径。

## 实跑

|指标|关闭经验|开启经验|
|---|---:|---:|
|已发送|8|8|
|完成评分|6|6|
|首次全部通过|3|2|
|通过行为检查|19/23|17/23|
|候选包含目标声明|3/8|3/8|
|检索到经验|0/8|1/8|
|已知 Token|20,376，缺 1 次|15,930|
|宿主总秒数|490.01|128.89|

[逐题结果](results.json)中两侧完成评分的题目不同。只有第 3、4、6、7 题构成完整配对，双方都通过第 4、7 题，其余两题均失败。完整配对没有经验命中，无法评估增益。第 5 题关闭侧耗尽输出额度，第 8 题关闭侧连接中断。第 1、2 题开启侧检查进程退出码为 1，未计行为分。补丁分别把函数说明放在 if 和 elif 之间、删掉了 try 对应的异常处理。宿主仍有 memory.jsonl 快照占用告警。归档通过完整性审计，晋级门禁因缺失有效运行记录停止。

## 实跑后离线修正

b9c7360 处理跨行 Python 签名、调用方和补充候选，并对明确提交了两个相邻可见目标的前置检查保留原函数说明位置。703 项测试通过。第 20–24 批已发送题的目标声明覆盖为 6/6、10/10、10/10、10/10、8/8。第 24 批第 1 题开启侧原始编辑经新协议展开后通过 4/4 项检查。未改写历史成绩。第 2 题仍缺有效的模型修复，无法从中断回执确定第 8 题的网络故障来源。覆盖率包括非首位候选，不能推断模型会选对函数。

## 本地复核

```sh
for n in 20 21 22; do python3.12 -B samples/auto-harness-live/replay_symptom_locations.py artifacts/upstream/study-$n; done
for n in 23 24; do python3.12 -B samples/auto-harness-live/replay_symptom_locations.py artifacts/upstream/study-$n --check-edits; done
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-24
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-24-evidence.zip 1fd0bafa3e077c3572a5ab39a2acad3c49c377e8abfea9b8a6a0ca9368618555
```
