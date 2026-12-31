# 跨引擎验证与跨仓记忆

第 46 批的可执行样例。Python 处理配对派发、归纳与评分。SDK 的 `RepositoryEvidenceLedger` 在附加复验中接收真实观测，独立重算跨来源资格。所有结果仅供评审，未改动默认运行路径。

## 不联网复核

从工作区根目录执行。公开报告支持验证任务分组、决策摘要、计费、重复派发、支持仓库、位图与晋级计算。无原始响应时不能独立证明模型来源或执行真实性。

```sh
python3.12 -B samples/auto-harness-live/verified46/audit46.py
(cd samples/auto-harness-live && python3.12 -B -m unittest discover -p 'test_*.py')
dotnet test --project tests/Dougong.Evolution.Tests -c Release --no-restore
```

## 本机回放

需要原始 artifacts/transfer46/study、仓库 Git 对象、deps、已封存的 jsc、原始 Node 26.15.1 与 Python 3.12.16 可执行文件、macOS sandbox-exec 和 .NET 11。原始内容保留在本机，公开文档只提交统计、决策与摘要。审计模式不用模型密钥。缺少 Git 对象时 bench.source 会尝试从 GitHub 重新克隆。不要执行来自不可信归档的二进制文件或测试夹具。

```sh
dotnet build samples/auto-harness-live -c Release --no-restore
cd samples/auto-harness-live/verified46
for step in live replay_sdk cascade challenge grade46 archive46 hardened
do
    python3.12 -B "$step.py" audit || exit 1
done
```

## 新建独立实验

保留历史工作区，在单独副本中准备新的 artifacts/transfer46/{repos,deps}。把此目录的 package.json 与 package-lock.json 复制进 deps，执行 npm ci --ignore-scripts。用 swiftc engines.swift -o 路径/jsc 编译本机探针。预先核准公开源码、夹具、依赖与隔离环境。JS 探针与模型代码分开执行，候选只在 sandbox-exec 限制下的 Node 进程运行，vm 单独使用没有安全隔离保证。对抗性代码应使用独立虚拟机。

先运行 live.py seal，再运行 live.py run。后者会向两家服务发送公开代码和观察并产生费用，使用进程级 MIMO_API_KEY 和本机桌面端选定的 GLM Anthropic 配置。禁止在代码或归档中保存凭据。每次请求先落盘唯一意图，中断不自动重试。仅在模型请求阶段提供凭据。

结束凭据进程后依次运行 replay_sdk.py、cascade.py、challenge.py、grade46.py、archive46.py 的 record 模式。使用新的报告目录，避免覆盖历史结果。cascade 在两组选择封存后记录探索性路由，challenge 只使用公开和保护输入，grade46 才读取隐藏输入并运行上游代码。分离依靠宿主流程和摘要校验，无法防止拥有工作区写权限的操作者同时更改程序与证据。

事后增加的 hardened.py record 独立复跑开发仓，把自动变异作为新增契约，SDK 同时重放原始证据并根据新反例撤销资格。其结果单独保存为 admission.json，不在原主实验归档内。

## 长期记忆边界

调用 `RepositoryEvidenceLedger.Replay` 时宿主提供规范化仓库与来源族、独立引擎标识、规则与补丁摘要、父提交、契约和按输入对齐的两次执行结果。对每条规则传入上代清单与全部可应用样本。旧证据丢失或变化时报错，调用者必须暂停该规则。引擎分歧、控制样本不足、反序不稳定或可观测错误使整条规则隔离。使用新规则摘要时从空历史重新验证。不可从已通过集合反推完整历史。该接口不验证宿主签名、引擎独立性或仓库血缘，也不负责持久化。集成方必须保存历史、可信绑定和被拒记录，不能在失败时仅保留旧资格。

仓库、规范 API 和调用夹具由实验者指定。这里验证的是有独立可运行标准实现时的正确性依据获取。无可信参考时应弃权。两个实现也可能共同偏离目标版本或忽略未观察到的副作用。
