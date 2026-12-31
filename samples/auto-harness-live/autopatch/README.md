# 仓库修复实验

从仓库根目录执行。第 43 批使用 macOS sandbox-exec、Python 3.12、Node 26、Git、.NET 11。样例会执行不可信程序，建议使用不含凭据的隔离工作机执行测试，模型客户端单独配置。Node vm 本身不构成安全边界。

## 离线审计

```sh
python3.12 -B samples/auto-harness-live/audit_autopatch.py
python3.12 -B samples/auto-harness-live/audit_autopatch.py --local
```

第一条检查公开汇总中的任务、选择、入库来源、计量和统计。第二条还需要原始 artifacts/transfer43、冻结运行时及仓库对象，逐文件核对 receipts.zip，再从模型回执重建补丁、执行公开与隐藏输入、复核事后反例。没有归档时不能从摘要恢复模型响应。--archive 只用于首次生成本地归档。不要覆盖原有实测目录。

## 新实验

仅在另一份干净工作区运行。prepare 会从 GitHub 取回缺失仓库。run 会使用本机桌面配置产生真实模型费用。中断后已记录派发的请求不会重发。单独运行主评测时可用 DOUGONG_AUTOPATCH_DIR 指定新目录，追加脚本固定依赖默认目录。以下按顺序运行。

```sh
sample=samples/auto-harness-live
out="$PWD/artifacts/transfer43"
dotnet build "$sample" -c Release -o "$out/cli"
python3.12 -B "$sample/autopatch/prepare.py"
python3.12 -B "$sample/autopatch/run.py" seal
python3.12 -B "$sample/autopatch/run.py" run
python3.12 -B "$sample/autopatch/run.py" audit
dotnet build "$sample" -c Release -o "$out/abstract-cli"
python3.12 -B "$sample/autopatch_generalize.py" run
python3.12 -B "$sample/confirm_autopatch.py" seal
python3.12 -B "$sample/confirm_autopatch.py" run
python3.12 -B "$sample/challenge_autopatch.py"
```

追加反例脚本按程序与补丁摘要回放。冻结摘要绑定编译产物，重新构建不保证重现相同字节或模型输出。

## 从真实 unittest 获取 SDK 覆盖

在可信隔离环境的干净 Git 根目录执行下列命令。输出文件放在仓库外。将生成对象作为症状模式任务的 Coverage 字段，宿主审核后再固定清单摘要。

```sh
python3.12 -IB /path/to/collect_coverage.py tests.test_math.Case.test_failure tests.test_math.Case.test_control
```

每个名称只允许一项测试，至少一项断言失败、一项通过。采集器在同一进程跟踪当前线程，拒绝加载错误、跳过、脏工作树和提交变化。它执行本地测试，调用方负责环境隔离及证据可信性。SDK 不会自动运行下载的仓库。
