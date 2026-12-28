# 第 20 批真实上游配对评测

2026-12-28，开发阶段中断，未晋级。4 对完整评分全部打平，开启侧 6 次请求均未检索到经验。无法估计经验泛化收益。

## 实验设计

SDK 8ce10cb，Desktop 0c18ab9，glm-5.3-flash。使用临时构建的 Desktop AgentHost，通过 IPC 调度。隔离副本的 ChatEvolution 将 baseline 和 candidate 分别写入 repository-cold 和 repository-memory，调用本地 SDK 时设置 firstOnly 和 coordinated，未改生产宿主。每次启动新进程，奇数题先关闭经验，偶数题先开启。宿主进程正常退出也可能伴随补丁拒绝或模型中断，按 SDK 回执判定。

[题目](../../../samples/auto-harness-live/upstream/cases20.py)来自 [boltons](https://github.com/mahmoud/boltons) 和 [inflection](https://github.com/jpvanhal/inflection)。已核对前 19 批题目未使用这两个仓库。沿用第 19 批 23 条训练记录。14 个独立上游提交共 66 个输入，父树和训练补丁通过 verify_upstream_sources.py 校验。仅评估指定行为，未覆盖完整上游测试套件。

## 开发阶段

|题目|关闭经验|开启经验|
|---|---:|---:|
|1 迭代器零次分割|首行锚点不符，拒绝|4/4|
|2 空串小驼峰转换|4/4|4/4|
|3 字节单位边界|5/5|5/5|
|4 URL 分隔符转义|5/5|5/5|
|5 等比退避倍率为一|4/4|4/4|
|6 标题序数后缀|响应中断|2/5|

12 次调度，11 份用量记录。两侧仅第 2–5 题可以完整配对，各通过 18/18 个行为检查。首题开启侧未命中经验，不能将单侧通过归因于检索。第 6 题两侧都只定位到 camelize，目标是 titleize。关闭侧 155.34 秒后抛出 InvalidWireResponseException，记录 8,198 个 SSE 负载。与第 19 批现象相近，现有证据无法确认原因。

关闭侧实测 193.06 秒，已知 6,398 tokens，缺第 6 题用量。开启侧 64.44 秒，9,847 tokens。中断导致总用量不可比，不能推断资源改善。宿主日志还报告 memory.jsonl 被占用导致文件快照失败，评测用 Git 树及 SDK 检查回执单独核验。

原始 upstream/audit.py 因缺少首题关闭侧 run.json 停止，未通过开发门槛。未重发或补分，第 7–14 题均未调度。离线归档审计增加了对 IPC 正常结束但 SDK 拒绝或中断的识别，这些尝试不计入完整配对。未改变晋级条件。

[逐题记录](results.json)包含上游提交和已调度结果。原始证据包仅保存在本机。仓库根目录可执行以下只读核验。

```sh
python3.12 -B samples/auto-harness-live/verify_upstream_sources.py artifacts/upstream/study-20
python3.12 -B samples/auto-harness-live/audit_upstream_archive.py artifacts/upstream/study-20-evidence.zip da86cda506a6696923dfa36152ce2d35f2cba6a2271f93b24958d94a85523955
```

优先补充流式响应结束原因与用量缺失诊断，再用独立开发样本检查经验覆盖及相近函数消歧。后续独立评测排除本批全部 14 个提交。
