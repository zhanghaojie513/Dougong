# 第 22 批真实上游配对评测

2026-12-28，开发阶段未晋级。SDK 5521f9e，沿用第 21 批隔离 AgentHost 副本，替换 Ai 和 Evolution 程序集。模型 glm-5.3-flash，每侧单次提交，奇偶交替。沿用 23 条训练记录。[14 个目标](../../../samples/auto-harness-live/upstream/cases22.py)来自 more-itertools、underscore、ramda，共 60 个输入，修复提交与前 21 批去重。仅调度前 10 题，无补发、补分，后 4 题未发送。

|指标|关闭经验|开启经验|
|---|---:|---:|
|首次全部通过|1/10|1/10|
|完成行为评分|4/10|3/10|
|候选包含目标声明|2/10|2/10|
|检索到经验|0/10|6/10|
|行标识校验失败|5|6|
|达到输出上限|1|1|
|Token|37,288|35,214|
|宿主总秒数|474.38|296.31|

[逐题结果](results.json)显示关闭侧第 5 题通过，开启侧第 6 题通过。仅第 6 题两侧都完成评分，3/4 提升到 4/4，但没有检索到经验。6 次经验命中里只有第 5 题包含目标声明，且该侧提交被拒。原门禁因缺失完整 run.json 停止，资源总量包含被拒请求，不能据此判断有效修复的成本改善。

首题候选为 take，目标为 tail。第 2 题两侧仅看到 findIndex，目标为 max。第 3 题目标 swap 也未进入候选。行标识错误包括复制整行、只填哈希后缀、直接填源码。第 2 题开启侧与第 3 题关闭侧明确以 length 结束。20 次请求均有回执，未出现 SSE 中断。宿主仍有 memory.jsonl 占用导致的快照失败，已独立核对冻结源码。

建议先扩大源码候选覆盖并核验目标，再为工具提供可枚举的可见行标识，继续拒绝不可见或重复目标。用独立批次验证，不回填本批。

## 本地证据复核

```sh
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-22
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-22-evidence.zip c30725a94ac5e5420a7349d9e9cd9d810be72e3efa7156c990ed305320882512
```
