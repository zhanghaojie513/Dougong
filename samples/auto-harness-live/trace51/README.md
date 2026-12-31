# 仓库行为实验

在仓库根目录使用 .NET 11、macOS 和 Python 3.12。工作目录为 artifacts/transfer51。repos 下的 Git 仓库用双连字符替代组织名后的斜杠，需包含清单中的父提交和缺陷修复提交。deps 是隔离测试的 Python 依赖目录。本机使用 pytest 9.2.0、hypothesis 6.179.0、numpy 2.6.0、pandas 2.2.3、scipy 1.18.1 和各仓库必要的依赖。未完整锁定所有依赖。原始模型响应、仓库副本和本机测试轨迹保留在工作目录，未随源码分发。仅凭公开摘要无法重建原始响应。

本地有封存记录时，以下操作不调用模型。grade.py 会重跑隔离测试并在工作目录写入本次结果。

```bash
dotnet build samples/auto-harness-live -c Release
d=samples/auto-harness-live/trace51
python3.12 "$d/test_trace.py"
for batch in study transfer
do
  TRACE_BATCH="$batch" python3.12 "$d/audit.py"
  TRACE_BATCH="$batch" python3.12 "$d/grade.py"
  TRACE_BATCH="$batch" python3.12 "$d/conflicts.py"
done
```

新的真实请求由 online.py 和 transfer.py 发出，前者逐个积累配对历史，后者只读首轮用量与原测试摘要。沿用 verified46/live.py 的本机 GLM 配置。运行新实验请用独立工作副本及空的 study、transfer 输出目录。已有 .start 且缺少响应时中止，避免重复收费。原实验先派发部分基线，重跑时请求顺序及模型输出可能变化。report.py 将本地结果导出至历史报告目录。
