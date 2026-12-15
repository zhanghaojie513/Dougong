# 提交前语法检查：基础设施 v3

2026-12-07。基于 v2 的公开开发会话，新增编辑提交前的 C# 语法检查。四次新运行中，一次完成并通过 9/9，另外三次仍耗尽轮次。语法检查确实提前拒绝了三次非法编辑，未消耗公开验收次数；整体完成情况仍未稳定改善，未生成候选 Skill。

后续显式终结提交已按新合同实现并单独复测，见 [RESULTS-submit-v4.md](RESULTS-submit-v4.md)；本文件及旧组评分保持不变。

## 为什么调整

v2 四次运行均在公开验收中遇到过语法错误：缺失闭合括号、花括号或非法成员结构。公开验收只有两次，错误文件先写入、再用一次验收才能看到编译诊断，随后还需要读取、修正和重新验收，常在收尾前耗尽轮次。

v3 用固定 .NET SDK 自带的 Roslyn 解析候选文件，三种编辑入口 replace_text、replace_lines、apply_edits 都在提交前检查。语法错误返回最多八条诊断（代码、候选行列、英文消息）、保留的源文件哈希及 written=false；文件不变，公开验收与构建计数不变。相关修改可合并成一次完整事务，整批候选解析通过才提交。单处编辑也走同目录临时文件替换的提交路径。

这是语法检查，不解析引用和方法签名，不保证编译成功，更不保证行为正确。未定义变量、错误参数数量和业务规则仍由真实构建/公开验收发现；单元检查明确覆盖“语法合法但语义不正确仍需构建”的边界。解析器不执行候选代码，也不读取隐藏验收。

## 检查与配置身份

适配器、编辑与语法检查 42/42，新增六项覆盖三种编辑入口拒写、诊断坐标/保留哈希、验收预算不变、整批相关修改合法、语法与语义边界，以及临时文件清理：tool-checks.json (`../../artifacts/evolution/20261207-060804-corpus-adapter-check-45952fc1/tool-checks.json`)。自检 47/47：checks.json (`../../artifacts/evolution/20261207-060918-self-check-69f8f135/checks.json`)。两道开发题的历史旧版/修复版对照仍符合原预期。构建通过。

配置标识为 corpus-adapter.v3 / precommit-csharp-syntax.v1，工具版本为 4；保存 Roslyn CSharp/Core 程序集哈希。相对 v2，SDK Agent/Ai、任务 catalog、源码/驱动、原版 Skill、静态系统提示、budget-reminder.v1 及预算均不变，仅实验程序和编辑工具改变。仍是 Flash / Anthropic / thinking disabled，180 秒、12 轮、12 次请求、两次构建、两次公开验收。不同基础设施配置不能混作同条件重复或 Skill A/B。

## 四次预定开发复测

| 任务 / 重复 | 请求 | 模型阶段秒数 | 终态 | 最终宿主评分 |
|---|---:|---:|---|---|
| shell-home / 1 | 11 | 62.60 | Completed | 9/9 |
| shell-home / 2 | 12 | 42.73 | ToolRoundLimitReached | 未评分 |
| job-retention / 1 | 12 | 111.46 | ToolRoundLimitReached | 未评分 |
| job-retention / 2 | 12 | 70.79 | ToolRoundLimitReached | 未评分 |

shell-home 两次各有一次语法错误编辑被拒写，修正后都只调用一次公开验收且通过 3/3。第一轮完成终态后冻结源码，宿主 public 3/3、acceptance 6/6。第二轮在最后一轮才通过公开验收，之后已无请求额度形成完成终态；按原评分合同仍为未完成，未执行最终验收，不能事后改计成功。

job-retention 第一轮没有出现语法拒写，但产生五次过期哈希错误；公开构建报 CS7036（修改方法签名后没有更新所有调用点），属于语义编译问题，不是语法检查漏过了花括号。第二轮一次语法错误被拒写，公开验收为 2/3，仍未完成修复与收尾。

本组公开验收未再出现语法错误，三次语法拒写均保留了此前的目标哈希；但仍存在语义编译失败、业务失败与终态预算不足。小样本先后配置观察不能证明完成率或泛化改善。未依据结果更改配置、放宽验收或追加运行。

## 证据与下一步

manifest.json (`../../artifacts/evolution/20261207-061006-corpus-baseline-ec96a59b/manifest.json`)、report.json (`../../artifacts/evolution/20261207-061006-corpus-baseline-ec96a59b/report.json`)、diagnostics.json (`../../artifacts/evolution/20261207-061006-corpus-baseline-ec96a59b/diagnostics.json`)。47 次 HTTP 请求均为 200、实际发送 disabled、有终止信号，未观察到 thinking 事件。目标哈希、同题工具 schema 与提醒数量检查通过，验证/最终留出任务和 acceptance 案例名称未进入请求，未保存模型密钥。

v2 和 v3 的完整运行程序集及依赖分别保存在各组的 runner-snapshot，且与原 manifest 哈希一致；后续修改不会覆盖它们。原有 v2 记录见 [RESULTS-infrastructure-v2.md](RESULTS-infrastructure-v2.md)。

下一步优先明确终结提交协议：当前一次工具请求即占一轮，最后一轮 verify_examples 通过后仍需下一次模型响应才能形成 Completed。这是本轮直接观察到的收尾限制。若引入显式终结提交，应提前定义新配置的冻结与评分合同，测试后重新建立基线，不能补发请求或回算旧轮次的成功。验证与最终留出继续保留，尚无可复现的有效原版行为失败，不生成或激活候选 Skill。
