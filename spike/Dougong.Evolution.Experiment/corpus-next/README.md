# 扩展真实历史任务：原版基线

本目录独立于原 `corpus/`。新增六个来自真实历史提交的缺陷，先固定四道开发题、两道保留评测题，再运行原版 Skill。原来已使用的开发题、验证题、SkillDiscovery/CSV 题均不作为新样本；原最终留出保持封存。

| 任务 | 真实缺陷 | 修复提交 | 划分 | 旧版检查 | 修复版检查 |
|---|---|---|---|---:|---:|
| manifest-snapshot | 调用者改动集合会改变插件清单 | c65f5f6 | development | 2/7 | 7/7 |
| workspace-gates | 不同会话实例没有共享工作区互斥 | e0cc01d | development | 4/8 | 8/8 |
| resource-base | 相对文件资源键按进程目录而非会话目录解析 | 5c7a2da | development | 3/7 | 7/7 |
| terminal-margin | 终端内容占满末列，自动折行导致错位 | 69ff4ee | development | 3/7 | 7/7 |
| plan-readonly | 计划模式漏放行现有只读/内存工具 | 39c097e | validation，保留 | 5/7 | 7/7 |
| stream-sentinels | 空字符串流式哨兵导致工具身份/结束判断错误 | 139cead | validation，保留 | 2/7 | 7/7 |

六个目标文件、六个修复提交；不是六个统计独立抽样。两个文件协调问题归同一 family 并放在同一开发划分；任务来自同一仓库和演进历史，也共享少量契约类型，不能宣称完全独立。流式题的目标是仓库中真实使用的 Comparison 连接器，属于比较基础设施，不把它称为生产 SDK 连接器。

## 来源与评测约定

`catalog.json` 固定父提交/修复提交、Git blob、SHA-256、只读依赖、包版本、合同、驱动及检查名称/旧版预期失败。目标使用实际完整历史文件，依赖使用真实历史源文件并验证在修复前后逐字相同。fixture 不引用当前/修复后 SDK 二进制，不用桩类替代产品逻辑。

每题只开放一个目标文件写入，依赖只读；宿主驱动不可由文件工具读取。public 可用于任务内反馈，acceptance 在提交后由宿主验证。任务级保留评测与题内 public/acceptance 是两个不同划分。新保留题只做已知历史版本的宿主控制，不调用真实模型。

驱动使用 `.cs.txt`，避免被实验项目编译。并发检查在持有第一把锁时启动第二次获取，确认阻塞后释放并等待完成；它有有限等待时间，仍只代表此环境中的这些交错。终端驱动走公开创建接口及输出捕获，以黄金字符串检查末列余量；不是完整真终端视觉验证。文件资源题明确要求新增的公开入口名，反射只用于兼容旧版缺少这些公开入口的情况；不依赖私有实现名称。流式题用假 HTTP 响应喂给真实历史解析器，不访问外部模型。

## 固定基线方案

四个开发任务各两次，新会话、新工作区，共八次，只加载原始 `repository-repair`。维持已有 v4 逐次配置：Flash / Anthropic / thinking disabled、180 秒、12 请求/轮、8192 输出上限、独立 build/公开验收各至多两次，原子编辑/语法保护与独立提交冻结不变。

批次外层截止时间为 40 分钟，以容纳八次最多各 180 秒及控制/构建时间；没有增加单次模型/工具预算。模型结果不会触发补跑、改题、重分组或生成 Skill。本轮不比较旧样本，不生成候选，不评测新保留题，不进入 SDK 扩展或激活。

## 校准修正与排除记录

首次宿主校准有一题构建失败：`terminal-clear` 需要同时变化的 Output 依赖，无法满足依赖保持不变的 fixture 约束，因此在模型调用前排除，换为同一 terminal family 的末列余量缺陷；划分没有移动。被排除的驱动保存在 `rejected/`，失败记录在 `artifacts/evolution/next-fixture-calibration/`。

第一次模型批次 `20261208-083524-expanded-baseline-f4ad0cf2` 在三个结果完成后中止：复核发现 resource-base 合同漏写驱动所要求的新增公开接口名称，terminal 驱动也可以改用公开创建接口而不依赖私有构造。修正并重复历史控制后，冻结 fixture revision 2，重新启动完整八次固定基线。原批次的结果和进行中取消记录保留，并通过 `excluded-calibration.json` 排除，不混入正式分母，也不作为 Skill 改写反馈。不能把重跑后的成绩差异解释为模型/Skill 改善。

最终冻结 catalog 为 `04EF70826E743F7CC80A5F3E7FFFA1E180BAF77A7DA05388BE02B581462C90B6`。六题两次宿主控制共 48 组均符合预期，修复版两次合计 86/86，旧版 38/86。旧版失败清单、任务划分和源文件没有按模型反馈改动。

## 命令

```bash
# 不调用模型；验证来源和历史前后控制。
python3 spike/Dougong.Evolution.Experiment/corpus-next/check_controls.py --split all

# 不调用模型；检查只允许固定原版开发基线，拒绝候选、保留题和非固定次数。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- next-selection-check

# 不调用模型；检查开发题在真实 C# 适配器中的控制。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- next-check

# 使用先前授权的 provider 环境；严禁把密钥写入代码/文档。
# 仅接受 development，固定两次。
dotnet run --project spike/Dougong.Evolution.Experiment -c Release -- next-run development

# 完整正式基线后只读分析及负向验证。
python3 spike/Dougong.Evolution.Experiment/corpus-next/analyze_baseline.py <baseline-directory>
python3 spike/Dougong.Evolution.Experiment/corpus-next/check_analysis.py <baseline-directory>
```

分析将明确提交后的编译失败、行为失败与未提交预算/基础设施问题分开；工具参数/语法错误作为额外观察记录，可能伴随通过或失败，不自动当作行为失败原因。按题给出重复失败项，不把同题多个检查当作多个任务。两次重复只用于发现信号，不证明稳定错误率或 Skill 因果缺陷。

`calibrate.py` 与 draft 是冻结前的准备记录，不是最终复核入口；重新执行准备脚本不会更改冻结 `catalog.json`。最终复核使用 `check_controls.py`。

扩展原版基线已完成：[正式结果](../RESULTS-expanded-baseline.md)。新增六题，四题八次正式运行通过 6/8；跨会话锁题一次行为失败、一次编译失败，新保留题和原最终留出未运行模型，没有新候选。一次校准中止及修正记录单列保留。

锁题的只读编译/额度诊断已完成，见 [诊断记录](../RESULTS-gate-budget-diagnosis.md)。发现四次公开验证均停在编译阶段，以及第二轮返回已知编译失败哈希；本轮未改工具/预算/Skill，也未运行新模型。

编译优先的工作流独立对照已完成，见 [本轮结果](../RESULTS-workflow-ablation.md)：两组整题通过均两次、行为反馈均 3/4，实验组另有一次未提交，保留现有工作流。原 Skill、工具和预算未改变。

工作流实验命令：`workflow-check` 不调用 provider；`workflow-run development` 固定两题八次，只替换 terminal reminder 的一段建议。实验入口保留以便审阅，不代表已采用该策略。
