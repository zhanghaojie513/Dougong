# 锁题开发验收 v3 与原版基线

2026-12-09。已补齐并校准锁题开发验收，然后冻结新版驱动、运行原 Skill 的两次固定基线。整题通过 **0/2**，两次均完成独立提交、可评分；一次公开程序执行超时并伴随验收行为失败，一次编译失败。没有新候选、补跑或激活，保留原 Skill 与原工具。

这是已消费开发题的事后评测改进，不是独立验证，也不与旧分数合并。新保留评测和原最终留出没有调用模型。

## 验收修订与校准

保留原驱动八项，新增四项，形成公开 5 项、独立验收 7 项：

- 公开 `serial-lease-ownership`：持有一个 Serial lease 时，释放另一个工作区的 Exclusive lease，不能错误归还串行许可。
- 公开 `single-instance-multiple-workspaces-reclaimed`：单实例依次使用八个工作区，归还全部 lease 并 Dispose 后，静态记账恢复初始数量。
- 独立验收 `dispose-peer-while-held`：peer Dispose 时另一实例持有工作区锁，新调用仍须等待持有者释放。
- 独立验收 `dispose-peer-while-waiting`：peer Dispose 时已有等待者，等待者仍能在持有者释放后取得锁。

回收的反射检查与跨实例行为检查一起使用，没有要求实现必须采用静态字典，也没有要求 lease 归还后立即清空表。历史修复版是在实例 Dispose 时归还表引用。这里覆盖特定生存期反例，不证明所有并发调度正确。

新文件放在独立的 `corpus-gates-v3/`，原 `corpus-next/catalog.json` 与原驱动保持原哈希。新版只包含 workspace-gates 开发题，仍使用相同历史前后代码、依赖与合同。新增两项公开案例属于反馈环境变化，所以不能把新分数直接与旧分数比较。

校准在模型调用前完成，七个控制全部符合预定要求：

| 控制 | 检出情况 |
|---|---|
| 历史修复前 | 公开 4/5、独立验收 2/7，失败名单与预定一致 |
| 历史修复后 | 12/12 |
| 合成实例私有锁表 | 检出跨实例协调失败 |
| 合成省略路径规范化 | 检出规范化路径别名失败 |
| 合成只回收一项 | 检出单实例多工作区回收失败 |
| 合成错误串行许可所有者 | 检出许可所有权失败 |
| 合成提前 Dispose peer 信号量 | 检出 peer 持有/等待生存期失败 |

合成样本只用于校准检出能力，不计入真实任务表现。第一次本地校准因工程遗漏 `IsPackable=false`，继承仓库 XML 文档检查而报 CS1574；补齐与正式 fixture 相同的工程配置后，在新目录重新校准。没有调整案例预期、降低警告要求或修改历史代码。初次失败工件与原因保留。

## 冻结方案与运行结果

模型、预算和工具与上轮 current 组一致：mimo-v2.6-flash / Anthropic / thinking disabled，8192 输出上限，180 秒、12 请求/轮、独立 build 最多两次、公开验证最多两次，每次验证先构建。仍用原 Skill、current terminal reminder、语法检查和原子编辑；没有启用编译预检。

实验入口 `gate-v3-run development` 只允许新开发 fixture 的原版两次基线；校验固定 catalog/校准报告哈希，并在模型调用前保存计划、代码、二进制、驱动、Skill 和策略快照。validation、final-holdout 和未知 split 均在 provider 调用前拒绝。

| 轮次 | 请求 | 模型阶段秒数 | 公开反馈 | 最终结果 |
|---|---:|---:|---|---|
| 1 | 12 | 105.04 | 第 11 轮公开程序超时，没有逐案例结果 | 公开 execution 失败；独立验收 2/7 |
| 2 | 12 | 67.22 | 第 9 轮 build 失败；未调用公开验证 | 编译失败 CS7036 |

原始汇总分别为 2/8 和 0/2：第一轮的分母是“一条 execution 失败记录加七项验收”；第二轮是 public/acceptance 各一条 build 失败。不能解读为分别执行八条或两条行为案例，也不能统一表示成 2/12 与 0/12。

第一轮没有触发 180 秒模型时限：模型完成了提交，但修复代码导致公开验收子进程超过 20 秒执行上限。它是可评分的程序执行失败，不是模型传输失败。独立验收中规范化、串行/独占混合、路径别名及两个新 peer Dispose 检查失败；peer 正常释放后的使用与原静态记账检查通过。

只读检查该源码可见，lease 归还只调用引用计数 Release，没有调用 SemaphoreSlim.Release；有等待者时，减少引用没有归还执行许可，与超时现象一致。路径键也仍只 Trim。这里没有用事后猜测补齐超时丢失的公开案例结果。

第二轮第 9 轮 build 已报告 `Releaser` 构造参数不匹配；第 11 轮修改了部分调用，第 12 轮提交，最终仍有一个调用缺少参数。既有流程允许提交未通过验证的尝试，因此它被正常评分为编译失败，没有伪造通过或替模型补修。

本批零次取得具体公开行为案例结果：第一轮只得到执行超时，第二轮只得到编译诊断。第一轮还表明当前整组 JSON 输出的局限：单个挂起可使此前公开检查结果也无法返回。下一项应优先调查逐案例限时与增量结果回收，单独版本化并校准后再评估；不能回算或修改本批分数。编译诊断修复不完整是另一个问题。

## 验证与边界

构建零警告/错误，自检 47/47，运行内工具/边界检查 53/53，校准 7/7，保留 split 拒绝 3/3，分析器负向检查 8/8。两次均加载原 Skill，独立末次提交/回执/封存源码和驱动哈希一致，提交后没有模型调用。

24 次请求均 HTTP 200 且有终止信号，实际发送 disabled 与 8192 输出上限，未观察到 thinking 事件。公开程序超时与上述传输状态分开记录。每次实际 reminder（含动态源码哈希、轮次、验证次数）核对通过；全部工具声明与上轮 current 组一致，编译策略为 syntax-only。冻结实验代码与当前文件哈希一致。

请求未检出保留题特有标识，文本工件未检出凭据模式。这是有限工件核查，不是完整的信息隔离证明。SDK、版本/API 基线与无关 WIP 未在本轮修改；未提交、推送或发布。

证据：冻结方案 (`../../artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36/baseline-plan.json`)、原始结果 (`../../artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36/report.json`)、基线分析 (`../../artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36/baseline-analysis.json`)、边界核查 (`../../artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36/boundary-audit.json`)、校准 (`../../artifacts/evolution/20261209-gate-v3-calibration-r2/report.json`)、采用决定 (`../../artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36/decision.json`)。

```bash
# 复核既有结果，不调用模型。
python3 spike/Dougong.Evolution.Experiment/corpus-gates-v3/analyze_baseline.py artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36
python3 spike/Dougong.Evolution.Experiment/corpus-gates-v3/check_analysis.py artifacts/evolution/20261209-022121-gate-v3-baseline-e2f1ad36
```
