# 第 23 批真实上游配对评测

开发阶段未晋级。SDK d839383，沿用第 22 批隔离 AgentHost，更换 Release SDK 程序集。glm-5.3-flash，每题两侧各一次，按奇偶交替。沿用 23 条训练记录。[14 个修复提交](../../../samples/auto-harness-live/upstream/cases23.py)来自 pytoolz/toolz 和 mahmoud/boltons，共 47 个输入，已与前 22 批去重。仅发送开发题 1–10，没有补发或补分。

## 启动前验证

698 项测试通过。定位器分别对声明上下文和操作近义词排序，最多返回三个候选。第 20、21、22 批已发送开发题的目标声明覆盖分别为 6/6、10/10、10/10。可编辑行使用单一标识，工具枚举与提示逐行一致，拒绝过期、重复、截断和拼接源码的标识。历史回放用于开发，不能估计新题通过率。

## 实跑

|指标|关闭经验|开启经验|
|---|---:|---:|
|完成评分|10/10|10/10|
|候选包含目标声明|7/10|7/10|
|首次全部通过|3/10|3/10|
|通过行为检查|22/34|21/34|
|命中经验|0/10|0/10|
|Token|31,163|32,047|
|宿主总秒数|115.44|178.04|

[逐题回执摘要](results.json)显示第 1 题开启侧新增通过，第 7 题失去通过。第 2、7 题合计丢失 5 项检查。没有任何新增通过可归因于检索到的经验。开启侧耗时比约 1.542，超过 1.5 上限，第 10 题单题耗时分别为 4.07 和 53.49 秒。Token 比约 1.028，符合上限。

第 4 题遗漏 dissoc，仅找到 remove、drop。第 8 题遗漏 OneToOne，第 10 题遗漏 diff。20 次请求均未发生行标识拒绝或 SSE 中断。不同批次的任务构成不同，不能将跨批差异完全归因于协议。宿主仍报告 memory.jsonl 占用导致快照失败。已独立校验冻结 Git 树及行为回执。证据包通过离线审计，晋级门禁在检查经验收益时失败。

## 本地复核

```sh
for n in 20 21 22; do python3.12 -B samples/auto-harness-live/replay_symptom_locations.py artifacts/upstream/study-$n; done
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-23
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-23-evidence.zip e17dbd2a56b81e4e9896bcf2cb8836d2cb7e2e207d9528f122d6bff8418451ca
```
