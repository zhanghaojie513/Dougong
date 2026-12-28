# 声明行为保护与经验检索复测

本轮接续[第 33 批](study-33/README.md)，只做离线工程验收。保持冻结成绩、晋级门槛和版本不变。

## 宿主接入

对使用 SymptomOnly 的任务，宿主先在固定提交上调用 `RepositoryRepair.RequiredProtectionAsync(id, scratch)`。返回值按文件、声明起始行和名称标识需要保护的声明。宿主为每项选取已知正确的行为输入与输出，在计划的 `NonTargetChecks` 中添加独立检查，把 `Protects` 设置为返回的声明。命令使用绝对路径，必须在原版和补丁版都返回 0。冻结更新后的清单并重新计算审批摘要，随后运行 `CheckReadinessAsync`。旧清单缺少必要的映射时会被拒绝。

唯一目标之外的候选和可静态解析的直接依赖都需要检查。目标有歧义时覆盖所有选择。依赖清单独立于提示中额外展示两个关联声明的限制。每个任务最多 16 个非目标检查，超限无法通过验收。清单中不能用只测另一函数的检查代替，也不能用错误版本的行号。

预览和派发前验证映射，预览不会运行宿主程序。实际派发入口保存 `protection.json`。补丁验证时在原版与候选克隆运行非目标检查，超时、输出截断、失败均阻止通过。绑定到声明的回执单列在 `Validation.Protection`，不参与目标得分。候选保护检查失败时不再进行目标评分。

## 经验与证据

检索保留各候选的匹配记录，只有同一定位决策选定的声明参与建议竞争。向量阈值、历史见证与冲突判定保留。针对等价条件、否定、正常域保持、错误异常类型、多个可疑参数增加正负例。agy 设计的 20 项独立测试初测 18 项通过，两个失败均因相邻分句描述正常域而误拒。修正后纳入常规测试。

静态调用图受索引范围和语法支持限制。动态派发、歧义导入、长函数索引窗口外调用可能无法识别。宿主负责确认检查确实执行了声明且样例足够，映射本身无法证明运行覆盖率。当前验证了协议和样例，真实仓库的经验有效覆盖率及泛化收益仍待独立新样本测量。

## 离线复现

```sh
dotnet build src/Dougong.Cli -c Release -p:NuGetAudit=false
dotnet test --project tests/Dougong.Evolution.Tests -c Release -p:NuGetAudit=false
dotnet test --project tests/Dougong.Kernel.Tests -c Release -p:NuGetAudit=false
(cd samples/auto-harness-live && python3.12 -B -m unittest test_score_ablation test_run_paired)
```

本机通过 Evolution 702 项、Kernel 198 项、Python 9 项。agy 在独立工作树复测 a54f6f7，首次因缺少 Release CLI 而有两项失败。补建 CLI 后全量 702/702 通过，零跳过，耗时 28.342 秒。其中独立审计样本单独运行 20/20 通过，已包含在 702 项中。
