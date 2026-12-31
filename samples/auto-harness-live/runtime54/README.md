# 第 54 批复验

从仓库根目录构建 Release 版。已提交的回执不含源码补丁、API 密钥或模型回答正文。以下命令用 .NET 11 和 Python 3.12 逐步恢复每一步的历史，重新执行 SDK 派发，检查用量及成绩。无需模型、外部仓库或 Node。

```bash
dotnet build samples/auto-harness-live -c Release
python3.12 samples/auto-harness-live/runtime54/report.py
```

## 完整本机回放

需要 macOS sandbox-exec、Node、原始响应和 artifacts/transfer54。repos 按 owner--repo 存 Git 仓库，deps 基于上一批 extra/deps，另含 agate、agate-sql、agate-dbf、agate-excel、isodate、parsedatetime、leather、pytimeparse、python-slugify、openpyxl、xlrd、xlwt 及其依赖。沙箱不能联网或启动子进程。为控制运行成本只选局部测试，执行器复用第 51 和 53 批。

```bash
set -e
d=samples/auto-harness-live/runtime54
python3.12 "$d/experiment.py" --repeat
python3.12 "$d/online.py"
python3.12 "$d/sensitivity.py"
python3.12 "$d/score54.py"
python3.12 "$d/callers.py"
```

source54.py 用标题和变更文件名筛选提交，用缺陷快照独立定位函数和覆盖文件。对新的仓库池，准备单独的工作副本和空输出目录，去掉重复来源后，把 ready 数据拆分成 tasks.json（去掉 tests 和 fix）与 blind.json（只保留 base、fix 和 tests），保持一一对应。按上面次序执行，给 experiment.py、online.py 加 --live 以实际请求本机配置的 GLM。使用前确认有权把待测代码发送给模型服务。先运行 score54.py --seal，再执行普通评分。脚本仅在没有开始标记时发送新请求。report.py --export 会更新文档中的摘要。

在线组与两组对照各自独立请求。原脚本中 observe 对父版和候选分别运行两次，要求测试及调用一致。初次向 SDK 提交时使用相等结果的压缩表示，封存前更改为重新执行第二次并比对，离线复核了全部 15 次选择。实际运行先做前 12 题，再追加三题。SDK 复核期间增加了默认服务的经验字段和成本统计，未更改这批实验的派发公式。原始回执和本地封存不随代码发布。公开摘要能重算选择和统计，不能替代服务商或第三方执行审计。
