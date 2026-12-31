# 第 52 批运行说明

从项目根目录运行。依赖 macOS sandbox-exec、Python 3.12、.NET 11 和本地 artifacts/transfer52。repos 目录按组织名、两个短横线和仓库名存放含清单提交的 Git 仓库，deps 存放 pytest 9.2.0 和各项目运行依赖。workalendar 需要安装元数据，归档缺失的 setuptools_scm 版本模块使用占位版本。测试不能联网或派生进程，只能写临时子目录。并非全仓测试环境。

有本地封存响应和历史样本时可以离线复查。期望从根目录独立运行脚本，两个阶段按顺序执行。评分只使用测试文件。report52.py、assertions.py 和 replay51.py 会更新文档输出，最后一项还依赖第 51 批本地记录。

```bash
set -e
d=samples/auto-harness-live/contract52
dotnet build samples/auto-harness-live -c Release
python3.12 "$d/test_contract.py"
python3.12 "$d/prepare.py"
python3.12 "$d/history.py"
python3.12 "$d/forecast.py"
for flag in 0 1
do
  export CONTRACT_HOLDOUT=$flag
  python3.12 "$d/seal.py"
  python3.12 "$d/grade52.py"
  python3.12 "$d/assertions.py"
  python3.12 "$d/report52.py"
  python3.12 "$d/normalize.py"
done
unset CONTRACT_HOLDOUT
python3.12 "$d/replay51.py"
```

新实验使用独立副本和空输出目录，先准备依赖、清单中的仓库与历史样本。每阶段在 seal.py 前依次运行 trial.py --live --adaptive、trial.py --live、review.py --live。forecast.py --live 是开发阶段另行计费的事后复核，放在开发评分之后。请求使用 verified46/live.py 的本机 GLM 配置。已有请求标记却无响应时中止。在线结果可能变化。评分、报告和诊断不参与训练。
