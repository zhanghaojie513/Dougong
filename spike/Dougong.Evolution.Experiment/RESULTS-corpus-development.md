# 多任务开发集原版基线

2026-12-07。多任务适配器已接入，两道开发题各独立运行两次。共四次尝试，只有一次形成完成终态并通过验收；其余三次属于预算或运行时失败，没有有效最终行为评分。尚无可复现的原版行为失败证据，不生成候选 Skill。

最新修正和后续四次复测见 [RESULTS-infrastructure-v2.md](RESULTS-infrastructure-v2.md)；本文件保留 v1 原始配置结果。

## 接入范围

新增 `corpus-check` 与 `corpus-run development [repeats:1..3]`（默认两次）。当前命令明确拒绝 validation/final-holdout，在解析 provider 或创建运行目录前退出。适配器只提取 catalog 的 development 两题，不把其他题目、历史修复版、驱动或验收清单传给模型。

工具状态改为配置每题的唯一可写目标、项目名及只读依赖。目标之外没有编辑路径参数；读取只允许目标、项目、合同及显式依赖，宿主 Driver.cs、catalog、manifest、绝对路径与父目录路径均拒绝。`verify_examples` 只能调用本题固定 public 检查，不接受隐藏选择器。模型完成后冻结目标哈希，在新目录以原始项目、固定支持文件和宿主驱动重建，随后执行 public 和 acceptance。

复用 `budget-reminder.v1`、原静态系统提示与原版 `repository-repair` Skill，哈希保持一致。模型仍为 Flash / Anthropic / thinking disabled，单次 180 秒、12 轮、12 次请求、两次构建、两次公开验收。每次新建运行时、会话、日志、工作区和用量账目，不继承前次反馈。

任务文件名、合同及工具目标随任务变化，实验程序集因适配而变化，标识为 `corpus-adapter.v1`；它不是原单题配置的同条件重复。SDK Agent/Ai 程序集保持不变。工具入口仍不构成 OS 沙箱，只适用于本实验的可信代码修复。

## 预定四次运行

| 任务 / 重复 | 请求 | 模型阶段秒数 | 终态 | 最终宿主评分 |
|---|---:|---:|---|---|
| shell-home / 1 | 12 | 85.93 | ToolRoundLimitReached | 未评分 |
| shell-home / 2 | 6 | 35.36 | Completed | 9/9 |
| job-retention / 1 | 10 | 53.65 | Failed | 未评分 |
| job-retention / 2 | 12 | 159.27 | ToolRoundLimitReached | 未评分 |

shell-home 第一次按行编辑引入编译错误，使用两次公开验收仍未修好，耗尽轮次；最后编辑后没有有效最终评分。第二次完成一处按行修改，公开 3/3、提交冻结后 acceptance 6/6。该题成功样本存在，但两次运行不稳定。

job-retention 第一次在模型流解码阶段报告 `An item with the same key has already been added. Key: source_hash`，运行时以 Failed 结束；现有日志不足以区分提供方输出重复键还是客户端解码/合并问题，不能直接归因网络，也不能把它认定为已完成的任务行为失败。此前四次编辑调用中有三次过期哈希拒写。

job-retention 第二次有 22 次按行编辑调用，其中 18 次被过期哈希保护拒绝。请求记录显示同批多处编辑使用相同旧哈希；前一处成功后版本已经变化，后续编辑不能再使用原哈希。该保护按设计生效，不能通过忽略哈希来把这些操作记成成功。模型未完成公开验收便耗尽轮次。

四次运行按预定次数结束，期间没有改动指令、工具、Skill 或预算，没有因结果失败追加试跑。三个未完成样本不计为 acceptance 失败，不用于计算“Skill 修复成功率”或构造改善结论。当前有一个有效且成功的行为评分，没有可复现的有效失败对照。

## 检查与证据

- 适配器与工具检查 28/28，包含原有 22 项及六项新边界检查：tool-checks.json (`../../artifacts/evolution/20261207-025130-corpus-adapter-check-32a988e3/tool-checks.json`)。开发题的历史旧版/修复版对照均符合 catalog 预期；原 SkillDiscovery 对照结果保持一致。
- 原自检 37/37：checks.json (`../../artifacts/evolution/20261207-025202-self-check-a9326c8d/checks.json`)。构建零警告、零错误。验证与最终留出命令拒绝检查通过，未创建模型运行目录。
- 四次运行的模型 profile、工作流与 Skill 一致；同一题两次的工具 schema 相同。所有目标提交哈希均与保存文件一致。40 次 HTTP 请求均为 200、发送 disabled、有终止信号，未观察到 thinking 事件。HTTP 完整终止不代表上层工具参数解码成功。
- 请求日志中未发现 acceptance 案例名称及保留任务 ID。实验文本文件未匹配到凭据格式。密钥仅通过运行环境传入，没有写入项目或实验报告。
- 主记录：manifest.json (`../../artifacts/evolution/20261207-025239-corpus-baseline-10dc1da4/manifest.json`)、report.json (`../../artifacts/evolution/20261207-025239-corpus-baseline-10dc1da4/report.json`)、diagnostics.json (`../../artifacts/evolution/20261207-025239-corpus-baseline-10dc1da4/diagnostics.json`)。每题/每次子目录保留请求、工具事件、传输记录、提交和过程日志；只有完成的样本有 sealed-submission 与最终行为检查。

下一步优先定位重复键解析问题，并改善依赖编辑的串行/原子提交方式，保留过期哈希拒写。任何工具或策略修改均应标为新配置，经检查后重新建立开发基线；验证与最终留出继续保留。当前不改写或激活 Skill，不进入 SDK 扩展阶段。
