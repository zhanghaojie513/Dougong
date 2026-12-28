#!/usr/bin/env bash
# 发布后验证：**从 nuget.org 下载实际包，核对内容与行为**。
#
# 为什么需要这一步：`dotnet pack` 成功、本地测试全绿，只能说明
# "我构建出来的东西是对的"。用户装到的是 nuget.org 上的那个包——
# 两者是不同的判断对象。这个仓库已经因此吃过一次教训：
# 包是从未提交的工作区打出来的，仓库与包对不上。
#
# 它还验证一个本地测不到的东西：**索引是否真的生效**。
# 推送成功与"能被 -flatcontainer 查到"之间有几十秒到十几分钟的间隔，
# 期间装包会失败。
#
# 用法：
#   bash scripts/verify-release.sh                    # 验证当前版本
#   bash scripts/verify-release.sh 0.1.15-alpha.1      # 验证指定版本
#   bash scripts/verify-release.sh --wait             # 等索引生效再验证
#
# 不需要 NUGET_API_KEY：只读公开源。
set -euo pipefail

DOTNET="${DOTNET:-dotnet}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

SOURCE="https://api.nuget.org/v3-flatcontainer"
DEFAULT_VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)"

WAIT=0
VERSION=""
for arg in "$@"; do
  case "$arg" in
    --wait) WAIT=1 ;;
    *) VERSION="$arg" ;;
  esac
done
VERSION="${VERSION:-$DEFAULT_VERSION}"

if [ -z "$VERSION" ]; then
  echo "无法确定版本号：Directory.Build.props 里没有 <Version>" >&2
  exit 1
fi

# 与 publish-nuget.sh 同一份包列表。两处不一致会让"发出去的包"与
# "验证的包"不是同一批，而那正是这一步要防的事。
PACKAGES=(HostProtocol Kernel Agent Evolution Hosting Ai Mcp Acp Cli)

echo "== 验证 $VERSION =="
echo

# ── 1. 索引可用性 ────────────────────────────────────────────────
# 推送成功 ≠ 能查到。这一步失败时给出等待建议，而不是笼统报错。
echo "== 1. 检查索引是否生效 =="
missing=0
for pkg in "${PACKAGES[@]}"; do
  lower="$(echo "dougong.$pkg" | tr '[:upper:]' '[:lower:]')"
  printf '  %-14s ' "$pkg"
  if curl -sfL --max-time 30 "$SOURCE/$lower/index.json" \
       | grep -q "\"$VERSION\""; then
    echo "已上架"
  else
    echo "未找到"
    missing=$((missing + 1))
  fi
done

if [ "$missing" -gt 0 ]; then
  if [ "$WAIT" -eq 1 ]; then
    echo
    echo "有 $missing 个包还没索引到。每 30 秒重试一次，最多 20 次…"
    for attempt in $(seq 1 20); do
      sleep 30
      missing=0
      for pkg in "${PACKAGES[@]}"; do
        lower="$(echo "dougong.$pkg" | tr '[:upper:]' '[:lower:]')"
        curl -sfL --max-time 30 "$SOURCE/$lower/index.json" \
          | grep -q "\"$VERSION\"" || missing=$((missing + 1))
      done
      echo "  第 $attempt 次：还缺 $missing 个"
      [ "$missing" -eq 0 ] && break
    done
  fi

  if [ "$missing" -gt 0 ]; then
    echo
    echo "还有 $missing 个包查不到。索引通常需要 10–15 分钟；" >&2
    echo "稍后重跑本脚本，或加 --wait 让它自己等。" >&2
    exit 1
  fi
fi

echo
echo "== 2. 下载并核对包内容 =="

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# 下载完整依赖链（HostProtocol / Kernel / Agent / Evolution）与 Ai：
# 既确认每个包都能下载且包含可加载的主程序集，也为下方孤立 restore
# 提供精确来源，保证反射核对加载的是刚从 nuget.org 下下来的 DLL。
CHECK_PACKAGES=(HostProtocol Kernel Agent Evolution Ai)
mkdir -p "$WORK/feed"

for pkg in "${CHECK_PACKAGES[@]}"; do
  lower="$(echo "dougong.$pkg" | tr '[:upper:]' '[:lower:]')"
  # lower 已经含 dougong. 前缀，不能再拼一次。
  url="$SOURCE/$lower/$VERSION/$lower.$VERSION.nupkg"
  nupkg="$WORK/feed/Dougong.$pkg.$VERSION.nupkg"
  printf '  %-14s ' "$pkg"

  if ! curl -sfL --max-time 120 "$url" -o "$nupkg"; then
    echo "下载失败"
    exit 1
  fi

  mkdir -p "$WORK/$pkg"
  if ! unzip -qo "$nupkg" -d "$WORK/$pkg"; then
    echo "解包失败"
    exit 1
  fi

  dll="$WORK/$pkg/lib/net11.0/Dougong.$pkg.dll"
  if [ ! -f "$dll" ]; then
    echo "包里没有 lib/net11.0/Dougong.$pkg.dll"
    exit 1
  fi
  echo "已下载（$(stat -c%s "$dll" 2>/dev/null || wc -c < "$dll") B）"
done

echo
echo "== 3. 反射核对公开类型 =="

# 用临时工程通过包依赖图引真实 DLL，而不是靠字符串搜字节：
# 字符串可能出现在注释、资源或调试信息里，"能搜到"不等于"能用"。
# packageSourceMapping 钉死 Dougong.* 只从刚下载的 $WORK/feed 解析，
# 外部传递依赖（如 Jint、Microsoft.Extensions.AI.Abstractions）从 nuget.org 解析。
PROBE="$WORK/probe"
mkdir -p "$PROBE"
FEED_DIR="$(cygpath -w "$WORK/feed" 2>/dev/null || echo "$WORK/feed")"

cat > "$WORK/NuGet.Config" <<EOF
<configuration>
  <packageSources>
    <clear />
    <add key="downloaded" value="$FEED_DIR" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="downloaded">
      <package pattern="Dougong.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF

cat > "$PROBE/probe.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Dougong.Ai" Version="$VERSION" />
    <PackageReference Include="Dougong.HostProtocol" Version="$VERSION" />
    <PackageReference Include="Dougong.Evolution" Version="$VERSION" />
  </ItemGroup>
</Project>
EOF

if ! "$DOTNET" restore "$PROBE/probe.csproj" \
     --configfile "$WORK/NuGet.Config" \
     -p:RestorePackagesPath="$WORK/packages" \
     --nologo >/dev/null; then
  echo "探针工程 restore 失败" >&2
  exit 1
fi

# 断言清单。**新增公开类型时在这里加一行**，否则"发上去了"这件事
# 没有检查——而这正是本脚本存在的理由。
cat > "$PROBE/Program.cs" <<'PROBE_CS'
using System.Reflection;

var failures = 0;

// **显式 LoadFrom**：只用引用项时程序集不会被预加载，
// AppDomain.GetAssemblies() 里查不到它——实测踩到过，6 条断言全报"无法加载"。
// 而那只说明加载方式错了，不是包有问题。
var probeDir = AppContext.BaseDirectory;
foreach (var dll in new[] { "Dougong.Ai.dll", "Dougong.HostProtocol.dll", "Dougong.Evolution.dll" })
{
    var path = Path.Combine(probeDir, dll);
    if (File.Exists(path)) Assembly.LoadFrom(path);
}

void Require(string typeName, string asmHint, params string[] members)
{
    var asm = AppDomain.CurrentDomain.GetAssemblies()
        .FirstOrDefault(a => a.GetName().Name == asmHint);
    if (asm is null)
    {
        Console.WriteLine($"FAIL 无法加载 {asmHint}（查找目录 {probeDir}）");
        failures++;
        return;
    }

    var type = asm.GetType(typeName);
    if (type is null)
    {
        Console.WriteLine($"FAIL 缺类型 {typeName}");
        failures++;
        return;
    }

    foreach (var member in members)
    {
        var flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
        var found = type.GetProperty(member, flags) is not null
            || type.GetField(member, flags) is not null
            || type.GetMethods(flags).Any(m => m.Name == member);

        if (!found)
        {
            Console.WriteLine($"FAIL {typeName}.{member} 不存在");
            failures++;
        }
    }
}

// ── 断言清单 ──────────────────────────────────────────────────
// 只列"推上去之后用户能用"的东西。内部实现不在这里钉。
Require("Dougong.Ai.DougongHome", "Dougong.Ai",
    "Root", "ConfigPath", "CredentialPath", "SessionsDirectory", "MemoryDirectory",
    "Resolve", "Describe");

Require("Dougong.Ai.UserPreferences", "Dougong.Ai",
    "Shell", "Memory", "ShowReasoning", "MemoryDirectory");

Require("Dougong.Ai.SecuritySwitches", "Dougong.Ai",
    "Current", "Shell", "Memory", "ShowReasoning", "MemoryDirectory");

Require("Dougong.Ai.CredentialFile", "Dougong.Ai", "DefaultPath", "TryRead", "Write");

Require("Dougong.Ai.ProviderConfigFile", "Dougong.Ai", "DefaultPath", "TryLoad");

Require("Dougong.HostProtocol.HostProtocolContract", "Dougong.HostProtocol",
    "Json", "RegisterDerivedType", "RegisteredExtensions");

// Dougong.Evolution：核心服务 + Auto Harness M1–M3 公开契约
Require("Dougong.Evolution.HarnessService", "Dougong.Evolution",
    "OpenAsync", "AdvanceAsync", "RunAsync", "ActiveAsync",
    "EvaluateProjectTransferAsync", "ReserveAsync", "ServeAsync");

Require("Dougong.Evolution.AgenticPatchOptions", "Dougong.Evolution",
    "MaxTokens", "MaxToolRounds", "MaxCheckRuns", "MaxOutputTokens",
    "Timeout", "RequireWorkspaceVerificationBeforeSubmit");

Require("Dougong.Evolution.AgenticPatchCampaign", "Dougong.Evolution", "RunAsync");

Require("Dougong.Evolution.AgenticPatchResult", "Dougong.Evolution",
    "Hypothesis", "EvidenceIds", "Usage", "ModelRequests", "CheckRuns",
    "Steps", "Validation", "PullRequest", "Reason");

Require("Dougong.Evolution.HarnessExtensionContracts", "Dougong.Evolution",
    "SubmissionContinuation", "AgentPlugin");

Require("Dougong.Evolution.IHarnessAgentPlugin", "Dougong.Evolution",
    "Name", "CreateTools", "CreateInterceptors",
    "CreateUserContextProvider", "EvaluateCompletionAsync");

Require("Dougong.Evolution.LoadedHarnessPlugin", "Dougong.Evolution",
    "Reference", "Manifest", "Plugin", "LoadAsync", "DisposeAsync");

Require("Dougong.Evolution.HarnessPluginRuntime", "Dougong.Evolution",
    "CreateEvaluationSession", "CreateRuntimeWithPlugin", "EvaluateCompletionWithPluginAsync");

Require("Dougong.Evolution.AgenticExecutablePatchPlanner", "Dougong.Evolution", "ProposeAsync");

Require("Dougong.Evolution.HarnessHostActivationGate", "Dougong.Evolution",
    "RequestActivationAsync");

Require("Dougong.Evolution.IMetaBehaviorEvaluator", "Dougong.Evolution", "EvaluateAsync");

Require("Dougong.Evolution.MetaHarnessCampaign", "Dougong.Evolution", "RunAsync");

Require("Dougong.Evolution.LocalMetaDraftDelivery", "Dougong.Evolution", "DeliverAsync");

Require("Dougong.Evolution.GitHubMetaDraftDelivery", "Dougong.Evolution", "DeliverAsync");

Require("Dougong.Evolution.AutoHarnessOrchestratorOptions", "Dougong.Evolution",
    "MinimumSessions", "MaxClustersPerRun");

Require("Dougong.Evolution.AutoHarnessOrchestrator", "Dougong.Evolution",
    "RunOnceAsync", "RunAsync");

// Dougong.Evolution：Auto Harness E1–E2 语义诊断、反思账本、帕累托锦标赛与进程外隔离插件
Require("Dougong.Evolution.GroundedLlmHarnessDiagnoser", "Dougong.Evolution", "DiagnoseAsync");

Require("Dougong.Evolution.HarnessReflectionLedger", "Dougong.Evolution",
    "RecordAsync", "ListAsync", "BuildReflectionLinesAsync", "BuildPromptConstraintsAsync");

Require("Dougong.Evolution.HarnessParetoTournament", "Dougong.Evolution",
    "ValidateOptions", "SelectBest", "CountDiffLines");

Require("Dougong.Evolution.IsolatedHarnessPlugin", "Dougong.Evolution",
    "StartAsync", "CreateProxyTools", "CreateProxyInterceptors",
    "CreateProxyUserContextProvider", "EvaluateCompletionAsync", "DisposeAsync");

Require("Dougong.Evolution.HarnessPluginWorkerHost", "Dougong.Evolution", "RunStdioAsync");

Console.WriteLine(failures == 0 ? "API: ALL PASS" : $"API: {failures} FAILURE(S)");
return failures == 0 ? 0 : 1;
PROBE_CS

if ! api_out="$("$DOTNET" run --project "$PROBE/probe.csproj" -c Release --no-restore -p:RestorePackagesPath="$WORK/packages" 2>&1)"; then
  printf '%s\n' "$api_out" | tail -20
  echo "反射核对失败" >&2
  exit 1
fi
printf '%s\n' "$api_out" | tail -20

if ! printf '%s\n' "$api_out" | grep -q "API: ALL PASS"; then
  echo
  echo "公开 API 核对不通过：包里的内容与预期不符。" >&2
  exit 1
fi

echo
echo "== 4. 行为核对：DougongHome 与 Dougong.Evolution 的边界 =="

# 只钉已经在本地测过、但值得在**发布包上**再确认的不变量：
# 1. DOUGONG_HOME 空值必须当未设置，避免把数据写进当前目录；
# 2. Dougong.Evolution 的插件契约名与安全默认开关在发布包中保持一致。
cat > "$PROBE/Program.cs" <<'BEHAVE_CS'
using System.Reflection;

var aiPath = Path.Combine(AppContext.BaseDirectory, "Dougong.Ai.dll");
var evoPath = Path.Combine(AppContext.BaseDirectory, "Dougong.Evolution.dll");
var aiAsm = Assembly.LoadFrom(aiPath);
var evoAsm = Assembly.LoadFrom(evoPath);
var home = aiAsm.GetType("Dougong.Ai.DougongHome")!;
string Root() => (string)home.GetProperty("Root")!.GetValue(null)!;

var failures = 0;

void Expect(string label, object? actual, object? expected)
{
    if (!Equals(actual, expected))
    {
        Console.WriteLine($"FAIL {label}: 实际 {actual}，应为 {expected}");
        failures++;
    }
}

var saved = Environment.GetEnvironmentVariable("DOUGONG_HOME");
try
{
    Environment.SetEnvironmentVariable("DOUGONG_HOME", null);
    var byDefault = Root();

    Environment.SetEnvironmentVariable("DOUGONG_HOME", "");
    Expect("空串当未设置", Root(), byDefault);

    Environment.SetEnvironmentVariable("DOUGONG_HOME", "   ");
    Expect("纯空白当未设置", Root(), byDefault);

    if (byDefault == Directory.GetCurrentDirectory())
    {
        Console.WriteLine("FAIL 默认 home 等于当前目录——数据会写进项目里");
        failures++;
    }
}
finally
{
    Environment.SetEnvironmentVariable("DOUGONG_HOME", saved);
}

var contracts = evoAsm.GetType("Dougong.Evolution.HarnessExtensionContracts")!;
Expect("AgentPlugin 契约名",
    contracts.GetField("AgentPlugin")!.GetRawConstantValue(),
    "agent-plugin.v1");
Expect("SubmissionContinuation 契约名",
    contracts.GetField("SubmissionContinuation")!.GetRawConstantValue(),
    "submission-continuation.v1");

var patchOptsType = evoAsm.GetType("Dougong.Evolution.AgenticPatchOptions")!;
var patchOpts = Activator.CreateInstance(patchOptsType)!;
Expect("AgenticPatchOptions 默认提交前必须验证工作区",
    patchOptsType.GetProperty("RequireWorkspaceVerificationBeforeSubmit")!.GetValue(patchOpts),
    true);

var orchOptsType = evoAsm.GetType("Dougong.Evolution.AutoHarnessOrchestratorOptions")!;
var orchOpts = Activator.CreateInstance(orchOptsType)!;
Expect("AutoHarnessOrchestratorOptions 默认跨会话最小聚类数",
    orchOptsType.GetProperty("MinimumSessions")!.GetValue(orchOpts),
    2);

var workerDllPath = Path.Combine(AppContext.BaseDirectory, "dougong-plugin-worker", "Dougong.Evolution.PluginWorker.dll");
var workerCfgPath = Path.Combine(AppContext.BaseDirectory, "dougong-plugin-worker", "Dougong.Evolution.PluginWorker.runtimeconfig.json");
Expect("PluginWorker.dll 经 buildTransitive 复制到输出目录", File.Exists(workerDllPath), true);
Expect("PluginWorker.runtimeconfig.json 经 buildTransitive 复制到输出目录", File.Exists(workerCfgPath), true);

Console.WriteLine(failures == 0 ? "BEHAVIOR: ALL PASS" : $"BEHAVIOR: {failures} FAILURE(S)");
return failures == 0 ? 0 : 1;
BEHAVE_CS

if ! behave_out="$("$DOTNET" run --project "$PROBE/probe.csproj" -c Release --no-restore -p:RestorePackagesPath="$WORK/packages" 2>&1)"; then
  printf '%s\n' "$behave_out" | tail -20
  echo "行为核对失败" >&2
  exit 1
fi
printf '%s\n' "$behave_out" | tail -10

if ! printf '%s\n' "$behave_out" | grep -q "BEHAVIOR: ALL PASS"; then
  echo
  echo "行为核对不通过。" >&2
  exit 1
fi

echo
echo "RELEASE-VERIFY: ALL PASS（$VERSION 已上架且内容符合预期）"
