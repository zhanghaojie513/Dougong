# 仓库修复策略的归纳和反馈实验

这是绑定可信宿主回执的研究入口。它使用真实模型配额，运行器只发布实验结果和晋级判断，不会激活策略或修改上游仓库。已完成的实验见[第 41 批](../../../docs/auto-harness-history/study-41/README.md)。

## 离线复核

在仓库根目录运行。第一条只读取公开的逐题结果，第二条还需要本机原始压缩包，第三条需要原始实验目录和依赖。第三条会使用已构建的本地 CLI 读取冷启动证据，不会发起新的推理。

```sh
python3.12 -B samples/auto-harness-live/audit_evolution.py
python3.12 -B samples/auto-harness-live/audit_evolution.py --receipts
python3.12 -B samples/auto-harness-live/evolve/run.py audit
```

## 复现实验

使用 macOS、sandbox-exec、Python 3.12、uv、Git 和 .NET 11。需要已还原依赖的 Desktop AgentHost 源码，默认由本地第 39 批宿主路径提供，也可设置 DOUGONG_TRANSFER_HOST。检查上游和运行脚本后，使用全新的实验目录。依赖目录和上游仓库缓存由不同运行共享，勿在评测中途修改。

```sh
d=samples/auto-harness-live/evolve
mkdir -p artifacts/transfer41
export DOUGONG_TRANSFER_ROOT="$(mktemp -d "$PWD/artifacts/transfer41/repeat.XXXXXXXX")"
uv pip install --python python3.12 --target artifacts/transfer41/deps -r "$d/requirements.txt"
bash samples/auto-harness-live/transfer/host.sh
python3.12 -B "$d/prepare.py"
python3.12 -B "$d/run.py" seal
```

`prepare.py` 检查 Git 提交、缺陷复现、修复后行为和保护输入。父提交与修复提交使用相同输入。每个仓库仅有一个任务。项目依赖由固定目录提供，旧版 dicttoxml 在探针中使用 collections.abc.Iterable 兼容别名。部分探针直接调用内部函数。宿主会检查非目标声明 AST 是否改变并重复执行共享烟测。它们没有覆盖完整上游测试套件。

以下命令调用 Desktop 已配置的 glm-5.3-flash，预期 60 次修复和至多两次策略生成。首次需要有效的 Anthropic 协议配置。密钥不会写入批次清单。中断后保留原始目录，已有开始记录的请求不会自动重发。

```sh
python3.12 -B "$d/run.py" run
python3.12 -B "$d/run.py" audit
```

## 学习边界

1. 仅首批四个冷启动任务可以提供初版的正例。先验证行为、派发、用量、检查记录和补丁，再传入问题与模型实际提交的编辑。策略规划器不接收参考补丁或验收答案。
2. 第二批四个任务交错跑关闭和初版。反馈包括两臂编辑、成败及宿主拒绝原因。只有上一版确实失败且有回执时才允许修订。无可用失败则保留初版。规划器不执行任何工具。
3. 候选策略是受长度限制的文本，由宿主固定摘要，作为不可信数据单独附加到修复请求。模型仍需自行选择编辑并通过原有编译、边界和行为检查。该实验没有学习新的可执行算子。
4. 剩余两批各四个任务各跑两次，三臂分别关闭、固定初版、固定修订版。每题三臂串行，不同仓库最多三路并行。第二次调整组别顺序。所有保留结果仅用于评估，不更新策略。
5. 首测成功须具备完整行为位图且全部通过。按仓库合并两次结果，分别对两个基准做单侧精确符号检验，各要求 p ≤ 0.025、无净退步仓库且四轮均严格胜出。所有请求需有计量。将学习、反馈和两次规划的全部开销计入修订组后，每 token 和每秒的通过数还须分别高于两个基准。时间按请求累加，未计入环境准备和离线评分。这里衡量的是本批有限样本的净收益。
