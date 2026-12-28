# 第 25 批真实上游配对评测

开发阶段中止，未晋级。实跑使用 4f0ac4f、隔离的 AgentHost 和 glm-5.3-flash。沿用 23 条训练经验、每侧一次提交及原晋级门槛。没有补发、补分或切换实跑版本。

[14 个上游修复](../../../samples/auto-harness-live/upstream/cases25.py)来自 python-string-utils、humanize 和 python-stdnum。已核对来源和前 24 批修复提交去重。启动前 709 项测试通过。本机 NaturalLanguage.en.1 为 14 个问题及 23 条经验生成 512 维句向量。14 个原始副本均通过独立语法和正常行为预检，两个故意破坏语法、行为的负例均被拦截。初次验证未覆盖在完整仓库上生成模型提示的过程。

## 实跑记录

|开发题|关闭经验|开启经验|
|---|---|---|
|1|2/4|2/4|
|2|正常行为预检拒绝|2/4|
|3|定位时中止，无请求回执|未发送|

[逐题记录](results.json)中共 4 次模型请求、1 对完整评分，没有整题通过。第 1 题两侧均未选中目标声明，开启侧命中的经验与实际问题不符。第 2 题关闭侧改变了独立正常样例的输出，预检阻止候选进入评分。第 3 题选中一个 287630 字节的第三方 JavaScript 文件，超出完整文件读取上限。隔离复现确认失败发生在 CaptureSourceAsync，早于模型调用。第 4–14 题未发送。未观察到 SSE 中断，样本不足以推断稳定性。

原始证据 ZIP 的 SHA-256 为 `bd91201787b61db381d94d765a65ff542644deab1b7189b636ebce2d374b9e80`。127 个文件的哈希均匹配。原晋级门禁在第 2 题关闭侧拒绝。完整归档审计在第 3 题关闭侧失败，宿主 IPC 返回完成，但仅有 started，缺少可审计的失败回执。未补造回执。宿主另有 memory.jsonl 被占用的快照告警。

## 后续离线验证

按 Git 固定树中的文件模式、大小和读取能力筛选候选，在请求前构建双侧提示，记录定位失败。向量检索增加语料背景相似度对照，过滤仅由异常消息产生的重合。710 项测试通过，前 10 题均能完成准备。未重新请求模型，不能据此判定定位准确率或经验增益。

```sh
dotnet run --project samples/auto-harness-live -c Release -- repository-ready artifacts/upstream/study-25/batch.json da09b36e643a986b96e8e49e6cc5e762babcca158cba364074b94b537df1991a 10
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-25
```
