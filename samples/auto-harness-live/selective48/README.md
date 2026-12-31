# 选择性经验调用

[RepositorySelective.cs](../../../src/Dougong.Evolution/RepositorySelective.cs) 增加可选的 RepositoryRepair.RunSelectiveAsync。现有 RunAsync 仍保留原来的显式对照语义。新接口支持空历史的 SymptomOnly 清单，可带独立的 RepositoryPolicy。调用者要提供可信开发样本、校准记录、来源族和建议字节预算。设置 MaxAdviceBytes 为 0 可禁止文本注入。

1. 宿主必须提供至少两条不同的原版失败检查和一条不变检查。命令须为受信任的绝对路径，校验运行在固定提交的新克隆中。宿主负责确认测试执行不同的行为、断言独立且没有泄题。命令不同不能证明语义独立。没有足够检查时拒绝启动选择性执行。
2. 本地尝试最多一个无歧义的候选。成功返回 local，不调用模型。候选无法通过时回退一次模型，验证基础设施不完整时停止。所有输出仅供审阅，原仓库保持不变。
3. 文本建议需要绑定策略摘要的跨来源校准、按来源和重复轮次通过 RepositoryTransferGate、成本改善，还要至少两个胜出来源与当前问题有局部词汇重合并超过最近平局。当前版本按词元集合 Jaccard 相似度至少 0.25 并共享两个词判断，属于保守的通用检索启发式，中文分词和语义改写可能漏召回。未满足条件时走 direct，模型不收到经验。选择本身不请求模型。校准数据由宿主认证，必须包含失利和学习成本，并按来源族合并派生仓库。提交的开发样本只供本次本地试验，不能自动写入长期记忆。
4. 保存 selection/intent.json 和 decision.json，按任务和实验根目录防止重复派发。使用新目录运行新版本。若已有声明而没有最终回执，应审查中断记录，不可直接重派。

## 离线复核

在仓库根目录运行，以下命令不调用模型。公开核算可检查派发、分组、回退、修正、重复和费用，完整回放还需本机受信任的第 46、48 批原始文件、macOS、Python 3.12、Node 26、JavaScriptCore 和封存版本的 Release 程序集。

```sh
python3.12 -B samples/auto-harness-live/selective48/audit48.py public
dotnet test --project tests/Dougong.Evolution.Tests -c Release --no-restore
(cd samples/auto-harness-live && python3.12 -B -m unittest discover -p 'test_*.py')
python3.12 -B samples/auto-harness-live/selective48/run48.py audit
python3.12 -B samples/auto-harness-live/selective48/revise48.py audit
python3.12 -B samples/auto-harness-live/selective48/audit48.py local
```

run48.py run 和 revise48.py run 会向已配置的 GLM 端点发送公开源码与执行观察并产生费用。若要重新实验，请使用隔离工作区、新的结果目录和新封存。运行器依赖 verified46 的原始父提交，未提供历史物料时请勿直接执行。SDK 的 Git 克隆只做目录隔离，实际运行不可信代码需要额外进程隔离。勿运行未经核验的归档程序。

[完整结果](../../../docs/auto-harness-history/study-48/README.md)
