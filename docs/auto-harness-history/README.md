# Auto Harness 实验恢复记录

2026-12-24 从本机会话的命令、文件片段和运行输出重建。历史报告保留原时间、结论和当时的路径。部分文件由多个片段拼接，无法证明与原工作区逐字节相同。请勿将历史报告中的命令直接当作当前运行手册。

## 第 19 批

[题目和输入](study-19/targets.json)包含 14 道题、68 个输入。py 和 js 分别表示 Python、JavaScript。before 是修复前的检查结果，afterPreview 是当时脚本打印的前 100 个字符，不能充当完整评分答案。

- [运行记录](study-19/runs.txt)中，False 表示关闭经验，True 表示开启经验。第一题两侧都定位到 move_zeros，各通过 2/5 个检查。
- 第二题开启经验侧的[提交](study-19/memory-edit.json)首行与可见源码不符。关闭经验侧的[中断记录](study-19/cold-error.json)包含 8,196 个 SSE 负载，缺少原始响应，无法判断具体原因。
- [历史审计](study-19/audit.txt)记录 4 次调度、1 个完成的配对。该批中止，未晋级。[离线调试](study-19/offline.txt)不能计入原成绩。当前仓库集成中断后调整的定位器。
- [来源索引](study-19/sources.json)列出对应的会话文件及行号。会话原文包含其他工作内容，不随仓库分发。

## 覆盖范围

[上游报告](auto-harness-upstream-results.md)及同目录其余 9 份历史报告来自旧会话的写入记录。仓库中的 upstream/cases1.py 至 cases18.py 和 cases.py 按历史修改顺序恢复，最后一份对应第 19 批。共 266 个题目位置，跨批次可能重复。训练条目与测试题分开保存。

[上游](upstream.sha256)、[克隆](clone.sha256)、[复杂案例](complex.sha256)和[其他实验](other.sha256)共记录 65 条 ZIP 摘要。[归档来源](archive-sources.json)列出每条记录对应的原始日志和行号。摘要仅用于找回 ZIP 后比对。未找回完整 ZIP、测试工作树、全部请求、响应和计时文件。部分克隆回归批次缺少摘要。

## 本地核对

在仓库根目录运行以下命令，可检查各批题目能否加载，并比对第 19 批输入和摘要。

```bash
python3.12 -B samples/auto-harness-live/upstream/verify_recovery.py
```

验证器和部分离线回放脚本在 samples/auto-harness-live 下。评分脚本依赖 macOS sandbox-exec、Node.js 和本地上游仓库。相关原始证据未找回，无法验证完整历史重放。不要用新运行生成的结果填补历史空缺。

当前源码另外补上了证据脱敏、记录诊断、跨会话聚合、失败回合任务草稿和宿主驱动调度。这些是机制补齐，不是第 17–19 批的新成绩，也不能代替独立真实任务上的改善证据。
