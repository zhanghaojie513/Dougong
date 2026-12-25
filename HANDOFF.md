# 交接：SDK 侧当前状态

> **给下一个会话的起点。** 只写"现在在哪、差什么、怎么接"。
> 设计理由看代码注释，不要去翻旧对话。
>
> 最后更新：2026-12-25。当前版本统一为 `0.3.0-alpha.2`（已发布至 nuget.org 并通过 `verify-release.sh`）。

---

## 一、三十秒接上

```bash
cd /Users/zhanghaojie/项目/my/dougong
git status                 # 提交后应干净
dotnet --version           # 应当 11.0.100
bash scripts/all-checks.sh # 见第四节"已知红项"
```

**当前版本：`0.3.0-alpha.2`，目标框架 `net11.0`。Auto Harness E1–E4（`GroundedLlmHarnessDiagnoser`、`HarnessReflectionLedger`、`HarnessParetoTournament`、进程外隔离插件 Worker `IsolatedHarnessPlugin` 与 `dougong harness` 完整 CLI 闭环）已发布至 nuget.org 并通过 `verify-release.sh`，八个 SDK 库的 ApiCompat 基线已刷新至 `0.3.0-alpha.2`。若再动版本号或基线，仍先遵循用户授权。**

### 必须先做的决定

动版本号或 API 基线之前**先问用户**（用户 2026-11-02 明确要求：
没有指示时不动版本号与 API 基线）。`version-not-already-published`
转红是提醒，不是故障。

---

## 二、最近三个版本做了什么

| 版本 | 内容 |
|---|---|
| `0.2.0-alpha.1` | **TFM 从 `net10.0` 升到 `net11.0`**（与桌面端同批升）。 |
| `0.1.25-alpha.1` | 删掉能力清单里的假缺口（"子进程无进程组"是错的，见第七节）。 |
| `0.1.24-alpha.1` | 接通推理强度档位：配置键 `reasoning_effort` 现在真的生效。 |

### TFM 升级的要点

- `.NET 11` 于 2026-11-10 发布，**是 STS（支持到 2028-05）**；
  `net10` 是 LTS（到 2028-11）。这是用更长的支持期换了更新的运行时。
- **使用者需要 .NET 11 运行时**。CLI 是 `dotnet tool`，装完运行就靠它；
  SDK 包使用方要把项目目标改到 `net11.0` 才拿得到 `lib/net11.0/` 的程序集。
- `global.json` 固定 `11.0.100`。
- **升级时改了 31 个文件、53 处 `net10.0` 硬编码**——分布在 tests、spike、
  scripts、docs 里。这类改动**改漏不会编译失败**，只在运行时找不到 DLL
  或发版验证时报错。改 TFM 时务必全仓 grep 一遍，并用
  **清空 `bin`/`obj` 后重建**来验证（旧产物会让漏改的路径"假通过"）。

---

## 三、C5 / C8：宿主契约与服务端（已完成）

桌面端当初把 C5（权限预设）、C6（AgentPreset）从 ⬜ 改成 ⏳。核实结果：

| 项 | 桌面端标 | 实际 | 结论 |
|---|---|---|---|
| C5 权限预设 | ⏳ | `PermissionPresets` 在引擎，CLI 在用 | **⏳ 成立**，契约已补 |
| C6 AgentPreset | ⏳ | **全仓库零实现** | **应退回 ⬜**（等能力，不是等契约） |
| C8 子 agent | ⏳ | `SubagentRegistry` 在引擎，装配在 CLI 应用层 | **⏳ 成立**，契约已补 |

### 补了什么

- `src/Dougong.HostProtocol/Permission.cs`：2 条命令 + 1 个事件
- `src/Dougong.HostProtocol/Subagent.cs`：3 条命令 + 2 个事件
- `src/Dougong.HostProtocol/Failure.cs`：`CommandFailedEvent` + 四种失败原因
- `src/Dougong.Hosting/ProtocolMapping.cs`：**引擎类型 ↔ 协议形状的映射**
- `src/Dougong.Hosting/HostProtocolServer.cs`：参考服务端

### ⚠️ 两个约束，答错就是假控件

**1. `HostProtocolServer` 不提供扩展点，别指望继承。**
类 `sealed`，分发点是私有 switch。即使去掉 `sealed` 也没用——分发逻辑
不认识宿主的命令，那些一律落到 `Unsupported`。
宿主有自己的协议命令时，**保留自己的服务端循环**，只复用契约类型与
`ProtocolMapping`。（桌面端实测：744 行 IpcServer 承载 `fs/*`、`models/*`，
用不上本类。）

**2. `IHostSessionProvider` 两个方法必须返回"引擎真正在用的那一份"。**

```csharp
// C5：presets 只 new 一次，既包进审批链，也交给 provider
var presets = PermissionPresets.CreateDefault(ApprovalPolicy.AskOnRisk);
var approver = new PermissionPolicyApprover(new PresetApprover(inner, presets));
// → dispatcher 用 approver；provider.Permissions() 返回 presets

// C8：subagents 只 new 一次，既给三个工具，也给 provider
var subagents = new SubagentRegistry(maxDepth: 3, maxConcurrent: 4);
// → SubagentTool/ListTool/ResultTool 都用它；provider.Subagents() 返回它
```

接错的表现：界面能切、服务端回成功，**但引擎行为不变**；
或者 `subagent/list` 永远为空而额度在烧。
两条检查钉着这件事：`permission-switch-affects-real-approval`、
`subagent-list-sees-real-registry`（反证都验过）。

### 事件驱动，不是轮询

```
subagent：Started 与 Completed 都推 subagent/updated，用 State 区分
permission：默认不广播；多界面场景（Dock 浮动窗）发 permission/watch 订阅
```

推送**不带 `RequestId`**（带了会被误认为某条命令的响应），`PushAsync` 强制检查。

### 传输：stdio

桌面端已定 stdio，并决定**自己做 serve 循环**——`dougong serve` 子命令
在本仓库**不存在**（`HostProtocolServer` 类有，CLI 入口没做）。
不要开 TCP localhost：协议无鉴权，同机任意进程都能发命令。

---

## 四、本地验证状态

2026-12-03 本地全量通过 83/83 套、198 项内核测试、ApiCompat 和 osx-arm64 单文件发布探针。该记录对应 `.3` 发布前验证；`.3` 现已发布，当前工作版本为 `.4`。

### ⚠️ CI 目前是停摆的

`.github/workflows/build.yml` 会在 push 到 `main` 时跑，但 GitHub Actions
预算被设成 $0（页面显示 `Usage blocked`），所以 **run 会立刻失败**。
那不是代码问题。**后果：Windows 与 Linux 两个平台完全没被验证过**——
TFM 升到 net11 之后尤其值得留意。

---

## 五、这个仓库的几条硬约束

1. **Plain 档必须逐字不变。** 自检套件跑在 `TerminalTier.Plain`（输出被重定向时
   一律降这一档），断言的是改造前的确切文本。新呈现逻辑一律限定在
   `Rich`/`Narrow`，判据是 `Output.Capability.Tier`。
2. **高度判据要成对钉。** `Banner` 的各档高度常量是**实测值**，
   改版式后必须重新实测并更新。
3. **不要并行跑 `all-checks.sh`。** `apicompat` 套会临时改
   `src/Dougong.Ai/ChatClientFactory.cs`。
4. **还原文件的验收标准**是 `git diff HEAD -- <file>` 空输出，不是 `git status` 干净。
5. **Spectre 会按 80 列兜底折行。** 自绘每一行都要按 `DisplayWidth` 截断，
   且**留最后一列不写**（写满会触发终端自动折行，后续定位全错）。
6. **`.gitattributes` 要求 LF。** 编辑工具写出 CRLF 后要转回 LF，
   否则 `bash scripts/*.sh` 会报 `invalid option name`。
7. **改 TFM / 改版本号后要全仓 grep。** 见第二节末尾。

---

## 六、macOS 与网络环境

| 项 | 说明 |
|---|---|
| `/var` 符号链接 | 临时目录断言要规范化，否则 `shell` 套会红 |
| 终端尺寸 | `Console.WindowHeight` 在 iTerm2 / Terminal.app / tmux 都能读 |
| 换行 | 比对文本时注意 `Environment.NewLine`（macOS 是 `\n`） |
| 脚本换行 | 仓库要求 LF；Windows 检出会带 CRLF，跑前先规范化 |
| GitHub 443 不稳 | 推送常报 `HTTP2 framing layer` 或超时，重试即可（`nuget.org` 通常正常） |

---

## 七、教训：三次"做了才发现不必做"

这几条都是踩过的，写下来免得重复：

**1. 子进程"无进程组"是个假缺口。**
能力清单曾写着"`ShellTool` 无进程组、无升级杀"，我据此实现了
perl `setpgrp` + 按组杀，写完也在 macOS 验过。然后做决定性实验：

```
父 sh 存活，子进程用 perl setpgrp 另建进程组 → Kill(entireProcessTree) → 残留 0
```

**`.NET` 的 `Kill(entireProcessTree)` 按父子关系遍历，能跨进程组。**
按组杀是重复劳动，实现已全部撤销。
**误判原因**：我拿 `(sleep 50 &) ; exit 0` 测出残留，但那个场景里命令
自己先退出了——而真实执行器只在 `WaitForExitAsync` 抛异常时调 `KillTree`，
那时父进程必然还活着。**把"理论漏洞"当成了"实际漏洞"。**

**2. 契约注释里的承诺要实测。**
"不认识的判别器会忽略"曾经是假的（实际抛 `JsonException`），
"穷尽 switch 编译期暴露"也是假的（`_ => throw` 让编译器认为已穷尽，
加枚举值零警告）。前者补了 `TryParse`，后者改了措辞。

**3. 检查本身会坏。**
`verify-release.sh` 缺 `curl -L`，把已上架的包报成"未找到"，
`--wait` 白等 10 分钟。**这类问题比被测对象坏了更误导**——
会让人以为推送失败，然后去重推一个已占用的版本号（不可恢复）。

**共同点：这三个都不是"写错代码"，是"没验证就相信"。**

---

## 八、还没做的

1. **CI 预算**（$0，见第四节）。要不要开、开多少，由用户定。
2. **Windows / Linux 平台上 net11 未验证**（因 CI 停摆）。
3. **能力清单里剩下的 ⬜/🟡 都等具体场景**——见
   `docs/dsh-capability-progress.md` 表头的说明。没有真实需求时不要按清单硬推。

## 2026-12-03 项目决策记忆

用户已明确批准将 SDK 源码与桌面端依赖升到 0.2.0-alpha.3，API 兼容检查继续使用既有发布基线。

新增 ProjectDecisionMemoryStore、来源与修订模型，以及 project_memory_search/read/propose 工具。候选修订在审核前保留旧的有效决策，停用后退出召回。历史保留原文摘录，写入使用修订号前置条件和独占写租约。默认召回上限为 5 条、6000 字符。

SDK 全量检查 83 套通过，内核测试 198/198，通过 ApiCompat 和单文件探针。新 project-memory 套件有 9 组检查，覆盖生命周期、并发、隔离、恢复、取消与真实工具派发。SDK 包位于 artifacts/project-memory；`.3` 已公开发布并由桌面端从 nuget.org 恢复验证。

同组桌面端通过 NuGet 包接入，管理入口为设置的通用分区。用法见 docs/project-decision-memory.md。

## 2026-12-04 结构化任务交接

用户已批准 SDK 源码和桌面端依赖升至 `0.2.0-alpha.4`；API 基线保持原值，本轮未发布 NuGet，也未提交现有工作区改动。

新增 TaskHandoffStore、TaskHandoffDraftBuilder、TaskHandoffWorkspace、TaskHandoffContinuation 及内容/快照/修订模型。真实会话生成草稿，用户补齐完成条件与下一步后确认。接续前比较 Git、文件摘要及精确决策修订，生成有界新会话输入。草稿不可接续，历史检查不代表本轮执行，引用资料不授予权限。

ProjectDecisionMemoryStore 改为复用内部 RevisionJournal；公共 API 与日志格式保持兼容。已用公开 `.3` 写入启用/候选修订，再用 `.4` 读取并校验摘要及状态，兼容检查通过。

`.4` 的 scripts/all-checks.sh 全量通过：84/84 套自检、198/198 项内核测试、ApiCompat、osx-arm64 单文件加载/卸载探针。新增 task-handoff 8 项，project-memory 9 项回归通过。正式版本本地包在 artifacts/task-handoff，早期 local 预览包留在 artifacts/handoff-preview，发布时勿混用。使用与边界见 docs/task-handoff.md。

### `.4` 发布后核验（2026-12-04）

用户已发布 `0.2.0-alpha.4`。8 个包均可从 nuget.org 下载，scripts/verify-release.sh 通过索引、公开 API 与行为检查；公开包各主程序集与 artifacts/task-handoff 中本地验证过的 DLL 摘要一致。README、入门安装命令与 Changelog 已更新为已发布状态。

.4 版本已占用；在该旧版本下运行 all-checks.sh 时 `tool-package-checks/version-not-already-published` 报红属于已发布版本的预期提醒，不可为了让检查全绿而自动升版本。源码版本与 API 基线仍须遵守前述用户授权规则。

桌面端发布后集成验证亦通过：使用独立临时包缓存与 HTTP 缓存、清除其他 NuGet 源及回退目录后，仅从 nuget.org 恢复完整 solution；已核实 Dougong 依赖的 `.nupkg.metadata` 来源均为公开源。随后 Release 构建 0 警告/0 错误，任务交接 21 项与项目决策记忆 13 项回归全通过。桌面端现可直接恢复公开 `.4` 依赖，无需本地 SDK 包源。

## 2026-12-04 按任务自动上下文（本地预览，未选正式版本）

新增 `TaskContextAssembler`，按非空当前任务检索当前工作区有效决策；候选不替代有效修订，停用退出召回。交接仅按显式精确关联读取并每轮复核，优先于自动决策；交接内容与复核保持原子完整，超预算整项省略。决策按最终包装+JSON的实际 UTF-16 长度二分裁剪，保留来源与省略原因、预算读数。见 `docs/task-context.md`。

`LoopAgentRuntime.UserContext` 新增可选 init 钩子，每个 RunAsync 只取一次临时 user 消息，不持久化、不送入摘要，重试和工具轮复用本轮快照，压缩重建不会重复，压缩预算和用量估算计入它。异常明确失败，取消传播。

同组桌面端已接通真实模型请求、IPC 和既有右栏上下文页；可排除精确修订、显式关联交接并查看来源/预算。接续路径只预填简短请求，交接正文每轮临时注入；只关联键/排除项/预算写入会话元数据。SDK 正式版本与 API 基线未动，桌面端正式依赖仍为公开 `.4`。本地集成需独立 `.5-local.1` 预览包与 `DougongSdkPreviewVersion` 参数，桌面端 `scripts/check-task-context-local.sh` 可复现。

本机验证：独立预览 feed + 全新 NuGet 缓存恢复/Release构建退出0，7库 pack/ApiCompat退出0；上下文36项、桌面交接21项与记忆13项通过；SDK context-usage7、compaction20、overflow9、retry9、task-handoff8通过；SDK Release solution构建退出0，内核198/198通过。上下文原生界面已渲染检查浅/深主题和两种accent。测试模型为脚本模型，不宣称在线调用。

云端曾成功收到 assembler v1/v2 全源码及SHA，但测试会话因模型配置503停止；最终v3转送遭 session not running，尚无独立云端通过结论。最终源码SHA与完整源码转运文件在 `/tmp/dougong-task-context-sdk-transfer.json`，需协调者恢复云端后继续验收。未提交、push或发布，保留全部原有WIP与Evolution实验目录。


## 2026-12-07 按任务上下文最终复验

此前“云端尚未通过”记录已由新结果取代：新 Cloud workspace 入口通过任务 task_148_0924 恢复验收，原样 assembler SHA198f4994…263fd6 对公开Agent `.4`，21/21通过；两次成功编译的mutation分别使5项与2项行为断言失败，恢复后21/21通过。详见 docs/task-context-cloud-verification.json 与 docs/task-context-parallel-plan.md。

Mac 修复迟到响应/配置失败一致性后，追加接续必需交接预算边界：超预算创建拒绝，空会话重放重新验证与安装关联，运行前再次检查，必需策略随元数据保存。初始短输入不会在没有交接资料时静默送往模型。独立 `.5-local.2` feed/cache的整套solution Release构建0警告/0错误；上下文49、交接27、记忆13项通过，真实Host处理/IPC/Loop使用脚本模型验证。正式版本选择正在按第23行规则请求用户，未自动更改正式版本/API基线、发布或提交。

## 2026-12-07 用户批准移除外接集成后升级 `.5`

用户指示“先移除外接 PowerContext，再升级”，已执行：桌面专用面板、连接/Scope校验、远端工具注册、配置字段、测试IPC和测试工程均已移除；旧配置仅保留迁移过滤，不会按通用MCP启用。本地决策记忆、任务交接与按任务上下文继续保留；SDK本身的通用Mcp包不移除。完成移除后的预览54+27+13项通过后，将SDK源码与桌面实际依赖统一升到`0.2.0-alpha.5`，API基线保持原值。

`.5` SDK scripts/all-checks.sh全量通过：84套自检、198项内核、ApiCompat及osx-arm64单文件探针。完整8包位于artifacts/task-context-release，尚未公开发布；桌面端已从该正式版本本地源恢复并构建，独立缓存位于artifacts/task-context-desktop-cache。未提交或push，不改Evolution实验。桌面移除适配器后不再直接依赖Dougong.Mcp，其通用MCP配置入口和本地记忆能力保留。

桌面端最终scripts/all-checks.sh退出0：273项正向（上下文54、交接27、记忆13、架构94、UI85），148项反例全部符合预期。正式`.5`恢复图与实际Agent DLL/本地包一致，无外接记忆客户端依赖。SDK脚本/桌面脚本均完成，不存在待跑项。版本与发布状态说明已同步README、入门文档、任务上下文及交接指南；`.5`包尚未公开发布，API基线未动，未提交或push。

### `.5` 用户手动推送包准备

用户要求“打包好我推送”。已运行 publish-nuget.sh --dry-run（exit0，仅打包），8个正式`.5`包位于artifacts/final；逐一核对ID/版本/SDK依赖、SHA256，Agent DLL与此前验证的release包一致。准备时nuget.org的8个`.5`版本均未占用。未实际执行push。

artifacts/final/push-nuget.sh只推送当前SHA256SUMS校验通过的8包，按依赖顺序，不重建、不重打；从NUGET_API_KEY环境变量取key，支持--skip-duplicate重试。release-manifest.json保留包摘要与源码状态。用户在仓库根目录执行bash artifacts/final/push-nuget.sh即可；推送后再运行bash scripts/verify-release.sh 0.2.0-alpha.5核验公开源。修正发布脚本提示中的旧“7个包”为动态8包计数，发布流程逻辑未变。

## 2026-12-14 发布完成

当前版本统一升到 `0.2.0-alpha.6`。NuGet 上原有 8 个包的 `.5` 已占用，因此本次整套版本升级，而不是复用旧号；`Dougong.Evolution` 是首次发布的新包。

发布脚本和验证脚本已加入 Evolution，依赖顺序为 HostProtocol → Kernel → Agent → Evolution → Hosting → Ai → Mcp → Acp → Cli。正式产物位于 `artifacts/final`，共 9 个包，并生成 `SHA256SUMS`、`release-manifest.json` 与只推送不重打的 `push-nuget.sh`。源码头为 `1f972a4`，打包时工作区含 53 个未提交条目。

本地校验结果：

- `bash scripts/publish-nuget.sh --dry-run` 通过，9 个包齐全。
- `bash scripts/check-evolution.sh` 通过；Evolution 测试 155/155，独立包消费与程序集摘要校验通过。
- CLI 从 `artifacts/final` 独立安装成功，`dougong --version` 输出 `0.2.0-alpha.6`。
- `tool-package-checks` 全部通过；nuget.org 上 9 个 `.6` 版本均未被占用。

用户已自行将 9 个包推送到 nuget.org。随后运行 `bash scripts/verify-release.sh 0.2.0-alpha.6 --wait`，索引、包内容、公开 API 与 `DougongHome` 行为检查全部通过；最终结果为 `RELEASE-VERIFY: ALL PASS`。

## 2026-12-16 发布 0.2.0-alpha.7

用户已推送 9 个包。发布后索引、公开 API 和 DougongHome 行为检查通过。逐包下载后，除 NuGet 仓库签名外，包内文件与 artifacts/final 完全一致。使用独立缓存安装 CLI，版本为 0.2.0-alpha.7。只引用 NuGet 的 Evolution 消费项目通过自动晋级、反馈接入和能力包生命周期检查。

包内仓库提交号 f2e74e9 是打包时的父提交。完整源码包含在本次发布提交中。真实验收与使用边界见 [HarnessService](docs/harness-service.md)。
