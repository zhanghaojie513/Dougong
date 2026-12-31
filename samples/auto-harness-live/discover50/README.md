# 业务逻辑验证实验

在 macOS、Python 3.12 和 .NET 11 上运行。沿用 business47 的 Git 提取器，仓库放在 artifacts/transfer47/repos/owner--repo，origin 为 https://github.com/owner/repo.git，须包含 tasks.json 的父提交及 blind.json 的评分提交。候选和生成器是未受信代码，执行依赖系统 sandbox-exec，禁用网络、写入和派生进程并限制读取范围，不能用进程内 exec 替代。无模型凭据也可在本目录执行以下复核。

```sh
python3.12 -B -m unittest test_discover
python3.12 -B examples.py
```

examples.py 从公开的 programs.json 核对响应摘要，在隔离进程重新生成三套开发验证依据，最后检查历史一致性。完整私有回执、补丁和最初 SDK 运行目录只保存在实验机 artifacts/transfer50。原机从此目录执行以下命令复核历史选择和当前选择。先在根目录构建 samples/auto-harness-live 的 Release 版本。

```sh
python3.12 -B replay.py
```

trial.py 负责初始合成与派发。revise.py、consensus.py 和 reconcile.py 依次修正验证程序、独立计算和重新合成。grade.py、audit.py 和 supplemental.py 仅用于封存后评分。上述实验入口的 run 模式会发起实际模型请求，不能在封存目录改动或覆盖。修正脚本针对该实验的冻结阶段设计，重新选题需使用新的实验目录。

SDK 的 RepositorySolverPortfolio.Choose 默认检查来源稳定性。Explore 只供隔离研究。宿主仍须保证求解器标识、任务、计量、来源独立性和验证依据可信。排名不构成晋级或自动发布许可。历史评分只代表独立函数在有限输入上的行为。
