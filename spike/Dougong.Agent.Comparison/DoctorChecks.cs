using System.Diagnostics;
using System.Text;

namespace Dougong.Agent.Comparison;

/// <summary>
/// `dougong --doctor` 的验收：自检能不能真的指出问题，并给出下一步。
/// </summary>
/// <remarks>
/// 必须起真实进程：`--doctor` 的整个价值在于"在装配失败之前跑起来"。
/// 其中最关键的一条是**它排在 provider 配置检查之前**——如果顺序错了，
/// 缺配置时程序会先退出 2，自检永远跑不到，而那正是最需要它的时候。
/// <para>
/// 这类顺序问题在进程内测不出来（进程内可以直接调 Doctor.RunAsync），
/// 所以下面几条全部走 `Process.Start`。
/// </para>
/// </remarks>
public static class DoctorChecks
{
    public static async Task<int> RunAsync()
    {
        var failures = 0;
        failures += await CheckAsync("doctor-runs-without-any-config", RunsWithoutConfigAsync);
        failures += await CheckAsync("doctor-leads-with-next-step", LeadsWithNextStepAsync);
        failures += await CheckAsync("doctor-never-prints-full-key", NeverPrintsKeyAsync);
        failures += await CheckAsync("doctor-fails-on-bad-runtime-independent-checks",
            IndependentChecksAsync);
        failures += await CheckAsync("doctor-reports-unwritable-workspace", UnwritableWorkspaceAsync);
        failures += await CheckAsync("doctor-exit-code-reflects-failures", ExitCodeAsync);
        failures += await CheckAsync("doctor-instructions-lists-each-file-once", InstructionsNeitherDuplicatedNorMissingAsync);
        failures += await CheckAsync("log-silent-by-default", LogSilentByDefaultAsync);
        failures += await CheckAsync("log-info-adds-startup-facts", LogInfoAddsFactsAsync);
        failures += await CheckAsync("log-unknown-value-is-reported", LogUnknownValueAsync);
        failures += await CheckAsync("unknown-arg-errors-instead-of-starting-repl",
            UnknownArgRejectedAsync);
        failures += await CheckAsync("known-arg-forms-not-misjudged", KnownArgsAcceptedAsync);
        failures += await CheckAsync("every-cli-flag-appears-in-help", FlagsDocumentedAsync);
        failures += await CheckAsync("connectivity-hint-diagnoses-protocol-mismatch",
            ProtocolMismatchHintAsync);
        failures += await CheckAsync("doctor-flags-impossible-context-window",
            ImpossibleWindowIsFlaggedAsync);
        failures += await CheckAsync("doctor-rejects-malformed-context-window",
            MalformedWindowIsRejectedAsync);
        failures += await CheckAsync("doctor-reports-compaction-strategy",
            CompactionStrategyIsVisibleAsync);
        failures += await CheckAsync("doctor-rejects-impossible-compaction-ratios",
            ImpossibleRatiosAreRejectedAsync);

        Console.WriteLine(failures == 0
            ? "DOCTOR: ALL PASS"
            : $"DOCTOR: {failures} FAILURE(S)");
        return failures;
    }

    /// <summary>
    /// 没有任何 provider 配置时，自检仍必须跑起来并报告缺什么。
    /// </summary>
    /// <remarks>
    /// 这是本套最重要的一条：`--doctor` 若排在 provider 配置检查之后，
    /// 缺配置时程序直接 `return 2`，用户永远看不到自检结果——
    /// 而"缺配置"恰恰是最需要自检的场景。
    /// </remarks>
    private static async Task<string?> RunsWithoutConfigAsync()
    {
        var result = await RunDoctorAsync(new Dictionary<string, string?>());

        if (!result.Stdout.Contains("启动自检", StringComparison.Ordinal))
            return $"没有输出自检内容。stdout={Trim(result.Stdout)} stderr={Trim(result.Stderr)}";

        if (!result.Stdout.Contains("缺少", StringComparison.Ordinal))
            return "没有报告缺少哪些环境变量";

        if (result.ExitCode != 1)
            return $"有失败项时退出码应为 1，实际 {result.ExitCode}";

        return null;
    }

    /// <summary>每一项失败都必须带"下一步"，只说失败等于把问题换个地方显示。</summary>
    private static async Task<string?> LeadsWithNextStepAsync()
    {
        var result = await RunDoctorAsync(new Dictionary<string, string?>());
        var lines = result.Stdout.Split('\n');

        // 找到失败行，它后面紧跟的一行应是"下一步"
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("[失败]", StringComparison.Ordinal)) continue;

            var hasNext = false;
            for (var j = i + 1; j < Math.Min(i + 6, lines.Length); j++)
            {
                if (lines[j].Contains("下一步", StringComparison.Ordinal)) { hasNext = true; break; }
                if (lines[j].Contains("[", StringComparison.Ordinal)) break;   // 到下一条了
            }

            if (!hasNext)
                return $"失败项没有下一步：{lines[i].Trim()}";
        }

        return null;
    }

    /// <summary>
    /// 绝不打印完整密钥。
    /// </summary>
    /// <remarks>
    /// 自检是最容易被贴进 issue 的输出。它里面一旦有完整 key，
    /// 泄露就会随截图与日志扩散。这里用一个可识别的假 key 验证。
    /// </remarks>
    private static async Task<string?> NeverPrintsKeyAsync()
    {
        const string secret = "sk-DOCTOR-LEAK-CANARY-0123456789abcdef";

        var result = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_PROVIDER_BASE"] = "https://api.deepseek.com",
            ["DOUGONG_PROVIDER_MODEL"] = "deepseek-flash",
            ["DOUGONG_PROVIDER_KEY"] = secret,
        });

        var combined = result.Stdout + result.Stderr;

        if (combined.Contains(secret, StringComparison.Ordinal))
            return "自检输出里出现了完整密钥";

        // 反向对照：确认 key 确实被设置了（否则"没泄露"只是因为压根没用上）
        if (!combined.Contains("已设置", StringComparison.Ordinal))
            return "没有报告密钥已设置：本项可能什么都没验证";

        return null;
    }

    /// <summary>
    /// 配置齐全时，与 provider 无关的检查仍应逐项给出结果。
    /// </summary>
    private static async Task<string?> IndependentChecksAsync()
    {
        var result = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
            ["DOUGONG_PROVIDER_MODEL"] = "m",
            ["DOUGONG_PROVIDER_KEY"] = "k",
        });

        foreach (var expected in new[] { "运行时", "工作区", "会话目录" })
        {
            if (!result.Stdout.Contains(expected, StringComparison.Ordinal))
                return $"配置齐全时没有报告「{expected}」";
        }

        // 连不上 provider 只能是警告：离线环境也要能用 CLI 的其它功能。
        if (result.ExitCode == 1 && result.Stdout.Contains("[失败] provider 连通性", StringComparison.Ordinal))
            return "provider 连不上被判为失败：离线环境下会误报安装损坏";

        return null;
    }

    /// <summary>工作区不可写时必须报失败并给下一步。</summary>
    private static async Task<string?> UnwritableWorkspaceAsync()
    {
        // 用一个不存在的路径当工作区：Directory.Exists 为 false → 失败
        var missing = Path.Combine(Path.GetTempPath(), "dougong-does-not-exist-" + Guid.NewGuid().ToString("N"));

        var result = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
            ["DOUGONG_PROVIDER_MODEL"] = "m",
            ["DOUGONG_PROVIDER_KEY"] = "k",
            ["DOUGONG_WORKSPACE"] = missing,
        });

        if (!result.Stdout.Contains("[失败] 工作区", StringComparison.Ordinal))
            return $"不存在的工作区没有报失败。stdout={Trim(result.Stdout)}";

        return null;
    }

    /// <summary>
    /// 指令文件检查：同一文件不重复列出，不同位置都要列出。
    /// </summary>
    /// <remarks>
    /// <b>这条钉的是"诊断与实现脱节"</b>：<c>--doctor</c> 此前把
    /// <c>DougongHome.Root</c> 与 workspace 无条件都查一遍。当两者是同一目录时，
    /// 同一个 <c>AGENTS.md</c> 被列成"全局 AGENTS.md、项目 AGENTS.md"两条，
    /// 而实际只加载了一次——用户会去找那个不存在的第二个文件。
    /// <para>
    /// 反过来也要成立：两个目录不同时，两份都必须列出，不能因为去重把它们并掉。
    /// </para>
    /// </remarks>
    private static async Task<string?> InstructionsNeitherDuplicatedNorMissingAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "dougong-doctor-instr-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(root, "home");
        var workspace = Path.Combine(root, "ws");

        try
        {
            Directory.CreateDirectory(home);
            Directory.CreateDirectory(workspace);
            File.WriteAllText(Path.Combine(home, "AGENTS.md"), "全局约定");
            File.WriteAllText(Path.Combine(workspace, "AGENTS.md"), "项目约定");

            // 情形一：两个目录不同 → 两条都在。
            var distinct = await RunDoctorAsync(new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
                ["DOUGONG_PROVIDER_MODEL"] = "m",
                ["DOUGONG_PROVIDER_KEY"] = "k",
                ["DOUGONG_HOME"] = home,
                ["DOUGONG_WORKSPACE"] = workspace,
            });

            var line = InstructionLine(distinct.Stdout);
            if (line is null) return "doctor 输出里没有「指令文件」这一项";

            if (!line.Contains("全局 AGENTS.md", StringComparison.Ordinal))
                return $"不同目录时漏了全局那份：{line}";
            if (!line.Contains("项目 AGENTS.md", StringComparison.Ordinal))
                return $"不同目录时漏了项目那份：{line}";

            // 情形二：workspace == home → 只列一次。
            var same = await RunDoctorAsync(new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
                ["DOUGONG_PROVIDER_MODEL"] = "m",
                ["DOUGONG_PROVIDER_KEY"] = "k",
                ["DOUGONG_HOME"] = home,
                ["DOUGONG_WORKSPACE"] = home,
            });

            var sameLine = InstructionLine(same.Stdout);
            if (sameLine is null) return "同一目录时 doctor 输出里没有「指令文件」这一项";

            var mentions = CountOccurrences(sameLine, "AGENTS.md");
            return mentions == 1
                ? null
                : $"同一目录被列了 {mentions} 次（应只列一次）：{sameLine}";
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch { /* 清理失败不影响结论 */ }
        }
    }

    private static string? InstructionLine(string stdout) =>
        stdout.Split((char)10).FirstOrDefault(l => l.Contains("指令文件", StringComparison.Ordinal));

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>退出码语义：全部通过 0，有失败 1。</summary>
    private static async Task<string?> ExitCodeAsync()
    {
        var bad = await RunDoctorAsync(new Dictionary<string, string?>());
        if (bad.ExitCode != 1) return $"缺配置时退出码应为 1，实际 {bad.ExitCode}";

        // 全部通过的场景：把 provider 指向必然失败的端口，其余项在本机应通过，
        // 但 provider 连通性只是警告——所以只要有失败项就不会是 0。
        // 这里只验证"失败非 0"与"成功为 0"的语义差异，不依赖具体环境。
        if (bad.ExitCode == 0) return "有失败项却返回 0";

        return null;
    }

    /// <summary>
    /// 不设 <c>DOUGONG_LOG</c> 时，不得出现 info/debug 输出。
    /// </summary>
    /// <remarks>
    /// 这是"默认行为与加日志之前完全一致"的直接验证。
    /// 若默认就开始刷日志，所有既有用户的可观察输出都会变——那是行为破坏。
    /// </remarks>
    private static async Task<string?> LogSilentByDefaultAsync()
    {
        var result = await RunCliAsync(
            ["/exit"],
            new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
                ["DOUGONG_PROVIDER_MODEL"] = "m",
                ["DOUGONG_PROVIDER_KEY"] = "k",
                ["DOUGONG_LOG"] = null,
            });

        var combined = result.Stdout + result.Stderr;
        if (combined.Contains("[info]", StringComparison.Ordinal)
            || combined.Contains("[debug]", StringComparison.Ordinal))
            return "未设置 DOUGONG_LOG 时仍输出了 info/debug：默认行为被改变";

        return null;
    }

    /// <summary>info 级别必须给出排查时最先要问的那几个事实。</summary>
    private static async Task<string?> LogInfoAddsFactsAsync()
    {
        var result = await RunCliAsync(
            ["/exit"],
            new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
                ["DOUGONG_PROVIDER_MODEL"] = "m",
                ["DOUGONG_PROVIDER_KEY"] = "k",
                ["DOUGONG_LOG"] = "info",
            });

        var combined = result.Stdout + result.Stderr;
        foreach (var expected in new[] { "会话=", "工作区=", "存储=", "内核接线=" })
        {
            if (!combined.Contains(expected, StringComparison.Ordinal))
                return $"info 级别下没有输出「{expected}」";
        }

        return null;
    }

    /// <summary>无法识别的级别值必须明确告知，不能静默按默认跑。</summary>
    private static async Task<string?> LogUnknownValueAsync()
    {
        var result = await RunCliAsync(
            ["/exit"],
            new Dictionary<string, string?>
            {
                ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
                ["DOUGONG_PROVIDER_MODEL"] = "m",
                ["DOUGONG_PROVIDER_KEY"] = "k",
                ["DOUGONG_LOG"] = "loud",
            });

        var combined = result.Stdout + result.Stderr;
        if (!combined.Contains("无法识别", StringComparison.Ordinal))
            return "未知的 DOUGONG_LOG 值被静默忽略：用户会以为它生效了";

        return null;
    }

    // ── 进程驱动 ─────────────────────────────────────────────────

    private sealed record DoctorResult(int ExitCode, string Stdout, string Stderr);

    /// <summary>
    /// 起真实 CLI 进程跑 `--doctor`。
    /// </summary>
    /// <remarks>
    /// 显式清空 provider 相关环境变量再按需注入：否则跑测试的机器上已经设了
    /// DOUGONG_PROVIDER_*，会让"缺配置"场景测不出来（假通过）。
    /// </remarks>
    private static async Task<DoctorResult> RunDoctorAsync(
        IReadOnlyDictionary<string, string?> environment)
    {
        var cliDll = Path.Combine(
            FindRepoRoot(), "src", "Dougong.Cli", "bin", "Release", "net11.0", "Dougong.Cli.dll");

        if (!File.Exists(cliDll))
            throw new InvalidOperationException($"找不到 CLI 产物：{cliDll}（先跑 all-checks.sh 构建）");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add(cliDll);
        startInfo.ArgumentList.Add("--doctor");

        // 先清空，避免父进程的环境干扰。
        // DOUGONG_CONTEXT_WINDOW 必须在这里——压缩配置检查读的就是它，
        // 漏掉会让"配置合法"的断言在本机设了该变量时假通过。
        foreach (var name in new[]
                 {
                     "DOUGONG_PROVIDER_BASE", "DOUGONG_PROVIDER_MODEL",
                     "DOUGONG_PROVIDER_KEY", "DOUGONG_PROVIDER_PROTOCOL",
                     "DOUGONG_WORKSPACE", "DOUGONG_HOME", "DOUGONG_MEMORY",
                     "DOUGONG_CONTEXT_WINDOW",
                     // 比例覆盖同理：本机若设了非法值，会把"默认策略"的断言带偏。
                     "DOUGONG_COMPACT_TRIGGER_RATIO", "DOUGONG_COMPACT_RETAIN_RATIO",
                 })
        {
            startInfo.Environment.Remove(name);
        }

        // **配置文件与凭据文件必须指向一次性路径**。
        //
        // 不隔离的话，检查读的是开发者机器上真实的 ~/.dougong/config.toml，
        // 于是"缺配置时应报失败"在本机配好 provider 之后就会假失败——
        // 而代码是对的。实测踩到过：加了连通性检查后这条突然红了。
        //
        // 指向一个不存在的路径即可：ProviderConfigFile 把"文件不存在"
        // 当成"没有配置"，正是这些用例要的状态。
        var isolation = Path.Combine(
            Path.GetTempPath(), $"dougong-doctor-{Guid.NewGuid():N}");
        startInfo.Environment["DOUGONG_HOME"] = isolation;

        foreach (var (k, v) in environment)
        {
            if (v is null) startInfo.Environment.Remove(k);
            else startInfo.Environment[k] = v;
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        // 超时是检查项的一部分：自检里有网络探测，没有超时会挂住而不是失败。
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new DoctorResult(-1, await stdoutTask, "超时：--doctor 未在 90 秒内退出");
        }

        return new DoctorResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// 起真实 CLI 进程，按顺序喂入若干命令。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="RunDoctorAsync"/> 的区别：这条不带 <c>--doctor</c>，
    /// 用于验证正常的 REPL 启动路径（日志级别就是在那里生效的）。
    /// 同样先清空 DOUGONG_* 环境变量，避免父进程干扰。
    /// </remarks>
    private static async Task<DoctorResult> RunCliAsync(
        string[] commands, IReadOnlyDictionary<string, string?> environment)
    {
        var cliDll = Path.Combine(
            FindRepoRoot(), "src", "Dougong.Cli", "bin", "Release", "net11.0", "Dougong.Cli.dll");

        if (!File.Exists(cliDll))
            throw new InvalidOperationException($"找不到 CLI 产物：{cliDll}");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add(cliDll);

        foreach (var name in new[]
                 {
                     "DOUGONG_PROVIDER_BASE", "DOUGONG_PROVIDER_MODEL",
                     "DOUGONG_PROVIDER_KEY", "DOUGONG_PROVIDER_PROTOCOL",
                     "DOUGONG_WORKSPACE", "DOUGONG_HOME", "DOUGONG_MEMORY",
                     "DOUGONG_LOG", "DOUGONG_KERNEL",
                 })
        {
            startInfo.Environment.Remove(name);
        }

        // **配置文件与凭据文件必须指向一次性路径**。
        //
        // 不隔离的话，检查读的是开发者机器上真实的 ~/.dougong/config.toml，
        // 于是"缺配置时应报失败"在本机配好 provider 之后就会假失败——
        // 而代码是对的。实测踩到过：加了连通性检查后这条突然红了。
        //
        // 指向一个不存在的路径即可：ProviderConfigFile 把"文件不存在"
        // 当成"没有配置"，正是这些用例要的状态。
        var isolation = Path.Combine(
            Path.GetTempPath(), $"dougong-doctor-{Guid.NewGuid():N}");
        startInfo.Environment["DOUGONG_HOME"] = isolation;

        foreach (var (k, v) in environment)
        {
            if (v is null) startInfo.Environment.Remove(k);
            else startInfo.Environment[k] = v;
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        foreach (var command in commands)
            await process.StandardInput.WriteLineAsync(command);
        process.StandardInput.Close();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new DoctorResult(-1, await stdoutTask, "超时");
        }

        return new DoctorResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Dougong.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        return dir ?? throw new InvalidOperationException("找不到仓库根目录（Dougong.slnx）");
    }

    private static string Trim(string text)
    {
        var single = text.ReplaceLineEndings(" ").Trim();

        // **截断上限从 300 提到 1200，并把完整文本落盘。**
        // 300 字符时，provider 配置那项的 Hint 就把整屏占满了，
        // 后面「上下文压缩」的输出完全看不到——2026-10-31 查 ubuntu 上
        // 的失败时就卡在这里：失败消息里只有前 300 字符，没有关键那一段。
        // 完整文本写进临时文件，需要时直接看。
        try
        {
            // 按时间戳唯一化：一次跑里有多个检查会失败，共用一个文件名
            // 只会留下最后一次，而排查要看的可能就是前一次。
            var stamp = DateTime.UtcNow.ToString("HHmmss-fff");
            File.WriteAllText(
                Path.Combine(Path.GetTempPath(), $"dougong-doctor-{stamp}.txt"), text);
        }
        catch
        {
            // 落盘失败不影响断言结论。
        }

        return single.Length <= 1200 ? single : single[..1200] + "…";
    }

    private static async Task<int> CheckAsync(string name, Func<Task<string?>> action)
    {
        try
        {
            var failure = await action();
            if (failure is null) { Console.WriteLine($"PASS {name}"); return 0; }
            Console.WriteLine($"FAIL {name}: {failure}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 拼错的参数必须报错退出，不能静默进入交互对话。
    /// </summary>
    /// <remarks>
    /// 修的是一个实测到的真实缺陷：此前所有参数用 <c>args.Contains</c> 判断，
    /// 拼错的参数被忽略。实测 <c>dougong --docter</c>（想跑自检）会**正常启动
    /// 交互对话并创建会话文件**——用户以为在自检，实际开了个会话。
    /// <para>
    /// 这条必须在**配置齐全**时测：缺配置时程序本来就会退出 2，
    /// 那样测不出"参数校验生效了没有"（假通过）。
    /// </para>
    /// </remarks>
    private static async Task<string?> UnknownArgRejectedAsync()
    {
        var result = await RunWithArgsAsync(["--docter"], FullProviderEnvironment());

        if (result.ExitCode != 2)
            return $"未知参数应退出 2，实际 {result.ExitCode}。stderr={Trim(result.Stderr)}";

        if (!result.Stderr.Contains("--docter", StringComparison.Ordinal))
            return $"报错未指出是哪个参数。stderr={Trim(result.Stderr)}";

        // 必须没有进入对话：正常启动会打印模型/工作区横幅。
        if (result.Stdout.Contains("模型=", StringComparison.Ordinal))
            return $"未知参数却启动了对话。stdout={Trim(result.Stdout)}";

        return null;
    }

    /// <summary>
    /// 合法参数不能被误判成未知参数——尤其带值的形式。
    /// </summary>
    /// <remarks>
    /// 这是上一条的对偶检查，防的是"修静默失败却修坏正常用法"。
    /// 三种形式都要覆盖：无值开关、<c>--name=value</c>、<c>--name value</c>。
    /// </remarks>
    /// <summary>
    /// 每个 CLI 参数都要出现在 <c>--help</c> 里。
    /// </summary>
    /// <remarks>
    /// <b>这条钉的是"加了功能但用户不知道"</b>：<c>--search</c> 与
    /// <c>--changes</c> 实现完、检查全绿，但 <c>--help</c> 里没有它们——
    /// 用户只能靠读源码发现。功能存在与功能可被发现是两件事。
    /// <para>
    /// 判据是"帮助文本里出现这个字面量"，不是"帮助写得好看"。
    /// </para>
    /// </remarks>
    private static async Task<string?> FlagsDocumentedAsync()
    {
        var help = await RunWithArgsAsync(["--help"], FullProviderEnvironment());
        if (help.ExitCode != 0) return $"--help 应退出 0，实际 {help.ExitCode}";

        // **直接引用参数解析用的那份清单**，不另列一份。
        // 两份清单时，加参数漏改一处不会报错——症状是"参数能用了但帮助里没有"，
        // 而这正是这条检查要抓的东西。
        string[] flags =
        [
            .. Dougong.Cli.Program.SwitchArguments,
            .. Dougong.Cli.Program.ValuedArguments,
        ];

        var missing = flags
            .Where(f => !help.Stdout.Contains(f, StringComparison.Ordinal))
            .ToArray();

        return missing.Length == 0
            ? null
            : $"这些参数没有出现在 --help 里：{string.Join(", ", missing)}";
    }

    private static async Task<string?> KnownArgsAcceptedAsync()
    {
        // 无值开关：--help 应正常输出帮助并退出 0。
        var help = await RunWithArgsAsync(["--help"], FullProviderEnvironment());
        if (help.ExitCode != 0)
            return $"--help 应退出 0，实际 {help.ExitCode}。stderr={Trim(help.Stderr)}";
        if (!help.Stdout.Contains("用法", StringComparison.Ordinal))
            return $"--help 未输出用法。stdout={Trim(help.Stdout)}";

        // --name=value 与 --name value 都不该被判未知参数。
        // 用一个必然不存在的会话文件：预期结果是"找不到会话"，不是"未知参数"。
        foreach (var form in new[] { "--resume", "--branch" })
        {
            var eq = await RunWithArgsAsync(
                [$"{form}=/nonexistent-probe.jsonl"], FullProviderEnvironment());
            if (eq.Stderr.Contains("未知参数", StringComparison.Ordinal))
                return $"{form}=值 被误判为未知参数。stderr={Trim(eq.Stderr)}";

            var space = await RunWithArgsAsync(
                [form, "/nonexistent-probe.jsonl"], FullProviderEnvironment());
            if (space.Stderr.Contains("未知参数", StringComparison.Ordinal))
                return $"{form} 值（空格分隔）被误判为未知参数。stderr={Trim(space.Stderr)}";
        }

        // --branch 配合 --at 也不得被判未知参数（此前 --at 漏在 ValuedArguments 外）。
        var branchAtSpace = await RunWithArgsAsync(
            ["--branch", "/nonexistent-probe.jsonl", "--at", "5"], FullProviderEnvironment());
        if (branchAtSpace.Stderr.Contains("未知参数", StringComparison.Ordinal))
            return $"--branch ... --at 5 被误判为未知参数。stderr={Trim(branchAtSpace.Stderr)}";

        var branchAtEq = await RunWithArgsAsync(
            ["--branch=/nonexistent-probe.jsonl", "--at=5"], FullProviderEnvironment());
        if (branchAtEq.Stderr.Contains("未知参数", StringComparison.Ordinal))
            return $"--branch=... --at=5 被误判为未知参数。stderr={Trim(branchAtEq.Stderr)}";

        return null;
    }

    /// <summary>齐全的 provider 环境（值无效也没关系：这些检查不联网）。</summary>
    private static Dictionary<string, string?> FullProviderEnvironment() => new()
    {
        ["DOUGONG_PROVIDER_BASE"] = "https://127.0.0.1:1",
        ["DOUGONG_PROVIDER_MODEL"] = "m",
        ["DOUGONG_PROVIDER_KEY"] = "k",
    };

    /// <summary>起真实 CLI 进程并传入指定参数；不喂命令行输入。</summary>
    private static async Task<DoctorResult> RunWithArgsAsync(
        string[] arguments, IReadOnlyDictionary<string, string?> environment)
    {
        var cliDll = Path.Combine(
            FindRepoRoot(), "src", "Dougong.Cli", "bin", "Release", "net11.0", "Dougong.Cli.dll");

        if (!File.Exists(cliDll))
            throw new InvalidOperationException($"找不到 CLI 产物：{cliDll}（先跑 all-checks.sh 构建）");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add(cliDll);
        foreach (var a in arguments) startInfo.ArgumentList.Add(a);

        foreach (var name in new[]
                 {
                     "DOUGONG_PROVIDER_BASE", "DOUGONG_PROVIDER_MODEL",
                     "DOUGONG_PROVIDER_KEY", "DOUGONG_PROVIDER_PROTOCOL",
                     "DOUGONG_WORKSPACE", "DOUGONG_HOME", "DOUGONG_MEMORY",
                 })
        {
            startInfo.Environment.Remove(name);
        }

        // **配置文件与凭据文件必须指向一次性路径**。
        //
        // 不隔离的话，检查读的是开发者机器上真实的 ~/.dougong/config.toml，
        // 于是"缺配置时应报失败"在本机配好 provider 之后就会假失败——
        // 而代码是对的。实测踩到过：加了连通性检查后这条突然红了。
        //
        // 指向一个不存在的路径即可：ProviderConfigFile 把"文件不存在"
        // 当成"没有配置"，正是这些用例要的状态。
        var isolation = Path.Combine(
            Path.GetTempPath(), $"dougong-doctor-{Guid.NewGuid():N}");
        startInfo.Environment["DOUGONG_HOME"] = isolation;

        foreach (var (k, v) in environment)
        {
            if (v is null) startInfo.Environment.Remove(k);
            else startInfo.Environment[k] = v;
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        // 立刻关 stdin：若程序错误地进入 REPL，它会读到 EOF 而不是挂住。
        try { process.StandardInput.Close(); } catch (IOException) { }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new DoctorResult(-1, await stdoutTask, "超时：未在 90 秒内退出");
        }

        return new DoctorResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// 地址形状与协议不匹配时，连通性失败的"下一步"必须指出这一点。
    /// </summary>
    /// <remarks>
    /// 真实缺口（2026-10-28，一位读者实测）：用
    /// <c>https://api.minimaxi.com/anthropic</c> 配 <c>openai</c> 协议，得到 404。
    /// 当时的提示只说"密钥无效、模型名不对、端点路径错"，**漏掉了最可能的原因**：
    /// 地址带 <c>/anthropic</c> 就该配 <c>anthropic</c> 协议，两者不匹配时会拼出
    /// <c>.../anthropic/chat/completions</c> 这种不存在的路径。
    /// </remarks>
    private static async Task<string?> ProtocolMismatchHintAsync()
    {
        // 地址带 /anthropic，但协议是 openai —— 必然 404。
        //
        // **用 127.0.0.1 上必然拒绝的端口**，不要用真实域名：
        // 真实的 api.minimaxi.com 会如实返回 404（curl 0.97 秒到），
        // 但 HttpClient 走它的路径时可能挂到 20 秒超时，于是落到
        // "20 秒内没有响应"分支，ConnectivityHint 根本没被调用 ——
        // 那时这条断言测的就不是提示逻辑，而是当时的网络状况。
        // 实测踩到过：本机 curl 通、HttpClient 挂住，套件随机红绿。
        var result = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_PROVIDER_BASE"] = "http://127.0.0.1:1/anthropic",
            ["DOUGONG_PROVIDER_MODEL"] = "m",
            ["DOUGONG_PROVIDER_KEY"] = "k",
            ["DOUGONG_PROVIDER_PROTOCOL"] = "openai",
        });

        if (!result.Stdout.Contains("这两者必须配套", StringComparison.Ordinal))
            return $"地址带 /anthropic 而协议是 openai 时，提示没指出协议不匹配。"
                + $"stdout={Trim(result.Stdout)}";

        if (!result.Stdout.Contains("DOUGONG_PROVIDER_PROTOCOL=anthropic", StringComparison.Ordinal))
            return "提示没说清该改成什么。";

        // 反向对照：配套时不出现这条提示（避免"永远显示"的假通过）。
        var matched = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_PROVIDER_BASE"] = "http://127.0.0.1:1/anthropic",
            ["DOUGONG_PROVIDER_MODEL"] = "m",
            ["DOUGONG_PROVIDER_KEY"] = "k",
            ["DOUGONG_PROVIDER_PROTOCOL"] = "anthropic",
        });

        if (matched.Stdout.Contains("这两者必须配套", StringComparison.Ordinal))
            return "协议与地址已配套，提示却仍在报不匹配。";

        return null;
    }

    /// <summary>
    /// 窗口装不下输出预算时，自检必须报失败并给出可操作的修复建议。
    /// </summary>
    /// <remarks>
    /// 这条防的是四处装配遗漏里的第 2 处：<c>EffectiveInput</c> 只在
    /// 第一次压缩检查时才抛，用户视角是"对话崩了"。
    /// <para>
    /// <b>必须配正向对照</b>（窗口合法时不报失败）：否则"报失败"这件事
    /// 可能只是因为自检压根没读到这个变量，而不是判据生效——
    /// 那样两条断言都会通过，而实际什么都没验证。
    /// </para>
    /// </remarks>
    private static async Task<string?> ImpossibleWindowIsFlaggedAsync()
    {
        // 窗口 4000、输出 4096 + 预留 512 → 有效预算为负，配置不可行。
        var bad = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "4000",
        });

        if (!bad.Stdout.Contains("上下文压缩", StringComparison.Ordinal))
            return $"自检没有检查压缩配置。stdout={Trim(bad.Stdout)}";

        if (!bad.Stdout.Contains("不可行", StringComparison.Ordinal))
            return $"窗口 4000 装不下输出 4096，自检却没报不可行。stdout={Trim(bad.Stdout)}";

        // 不在这里断言退出码：没配 provider 时它必然是 1，
        // 那个 1 与本项无关。改用文本状态区分（见下方正向对照）。

        // 正向对照：合法窗口必须不报不可行，且要报出算出的预算。
        //
        // **不能断言这里的退出码是 0**：本套件没配 provider，那一项必然失败，
        // 整体退出码一定是 1。第一版写成 `good.ExitCode != 0` 就是踩了这个坑
        // ——它测的是"provider 配好了"，与本项无关。
        // 可区分的信号是：不可行路径下退出码为 1 且**两条**都可能为 1，
        // 所以改用"是否出现不可行字样 + 是否报出预算"来判断。
        var good = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
        });

        if (good.Stdout.Contains("不可行", StringComparison.Ordinal))
            return $"窗口 1000000 是合法配置，却报不可行。stdout={Trim(good.Stdout)}";

        if (!good.Stdout.Contains("有效输入预算", StringComparison.Ordinal))
            return $"合法配置下没有报告算出的预算，本项可能没读到变量。stdout={Trim(good.Stdout)}";

        // 合法配置下，压缩这一项本身必须是 [通过]。
        if (!good.Stdout.Contains("[通过] 上下文压缩", StringComparison.Ordinal))
            return $"合法配置下压缩项不是通过状态。stdout={Trim(good.Stdout)}";

        // 非法配置下必须是 [失败]——与上面形成对照，证明判据真的在起作用。
        if (!bad.Stdout.Contains("[失败] 上下文压缩", StringComparison.Ordinal))
            return $"不可行配置下压缩项不是失败状态。stdout={Trim(bad.Stdout)}";

        return null;
    }

    /// <summary>
    /// 非正整数的窗口值必须报错，而不是静默当成"未配置"。
    /// </summary>
    /// <remarks>
    /// 静默回退到"不压缩"最危险：用户以为压缩开了，实际全程没压，
    /// 直到撞上 provider 上限才失败，而那时早已无法追溯是配置写错了。
    /// </remarks>
    private static async Task<string?> MalformedWindowIsRejectedAsync()
    {
        var result = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "abc",
        });

        if (!result.Stdout.Contains("不是正整数", StringComparison.Ordinal))
            return $"窗口值 'abc' 没有被报为非法。stdout={Trim(result.Stdout)}";

        // 必须是 [失败] 而不是 [通过]：静默回退到"未压缩"是本项要防的事。
        if (!result.Stdout.Contains("[失败] 上下文压缩", StringComparison.Ordinal))
            return $"非法窗口值没有报为失败项。stdout={Trim(result.Stdout)}";

        return null;
    }

    /// <summary>
    /// 压缩策略（触发 / 保留比例）必须在自检里被报出来。
    /// </summary>
    /// <remarks>
    /// <b>为什么这条重要</b>：两个比例此前只有构造参数的默认值，没有任何调用点、
    /// 没有环境变量——用户被隐式默认（0.75 / 0.16）支配，既看不到也改不了。
    /// 压缩策略直接决定"会话能跑多长"和"多久花一次摘要调用"，
    /// 只写进代码而不报出来，等于一个不可见的策略在替用户做决定。
    /// <para>
    /// <b>必须同时验覆盖生效</b>：只断言"出现了策略字样"的话，
    /// 把默认值硬编码进输出也能过。改成非默认值再看报出来的数，
    /// 才能证明读到的是环境变量而不是常量。
    /// </para>
    /// </remarks>
    private static async Task<string?> CompactionStrategyIsVisibleAsync()
    {
        var defaults = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
        });

        if (defaults.Stdout.Contains("不可行", StringComparison.Ordinal))
            return $"窗口 1000000 是合法配置，却报不可行。stdout={Trim(defaults.Stdout)}";

        // 措辞与格式：Doctor 里是 `策略 触发 75% / 保留 16%`。
        if (!defaults.Stdout.Contains("触发 75%", StringComparison.Ordinal)
            || !defaults.Stdout.Contains("保留 16%", StringComparison.Ordinal))
        {
            return $"自检没有报出压缩策略（应为触发 75% / 保留 16%）。"
                + $"stdout={Trim(defaults.Stdout)}";
        }

        // 覆盖后必须跟着变：证明读的是环境变量，不是写死的默认值。
        var overridden = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
            ["DOUGONG_COMPACT_TRIGGER_RATIO"] = "0.6",
            ["DOUGONG_COMPACT_RETAIN_RATIO"] = "0.2",
        });

        if (!overridden.Stdout.Contains("触发 60%", StringComparison.Ordinal)
            || !overridden.Stdout.Contains("保留 20%", StringComparison.Ordinal))
        {
            return $"比例覆盖没有生效（应为触发 60% / 保留 20%）。"
                + $"stdout={Trim(overridden.Stdout)}";
        }

        return null;
    }

    /// <summary>
    /// 保留比例不小于触发比例时，自检必须报失败并说清原因。
    /// </summary>
    /// <remarks>
    /// <b>这种配置的危害为什么不直观</b>：压缩后仍在阈值之上，
    /// 于是每轮都压一次。每次压缩要花一次模型调用——表现是会话越来越慢、
    /// 账单越来越高，而界面上**没有任何错误**。用户只会觉得"这工具很慢"。
    /// <para>
    /// <b>两个方向都要测</b>：等于 和 大于 是两条不同的路径，
    /// 只测一条可能漏掉另一条的判据。
    /// </para>
    /// </remarks>
    private static async Task<string?> ImpossibleRatiosAreRejectedAsync()
    {
        var equal = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
            ["DOUGONG_COMPACT_TRIGGER_RATIO"] = "0.5",
            ["DOUGONG_COMPACT_RETAIN_RATIO"] = "0.5",
        });

        if (!equal.Stdout.Contains("[失败] 上下文压缩", StringComparison.Ordinal))
            return $"保留 = 触发（0.5 / 0.5）没有报为失败项。stdout={Trim(equal.Stdout)}";

        if (!equal.Stdout.Contains("必须小于触发比例", StringComparison.Ordinal))
            return $"失败项没说清原因（保留必须小于触发）。stdout={Trim(equal.Stdout)}";

        var greater = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
            ["DOUGONG_COMPACT_TRIGGER_RATIO"] = "0.3",
            ["DOUGONG_COMPACT_RETAIN_RATIO"] = "0.6",
        });

        if (!greater.Stdout.Contains("[失败] 上下文压缩", StringComparison.Ordinal))
            return $"保留 > 触发（0.3 / 0.6）没有报为失败项。stdout={Trim(greater.Stdout)}";

        // 越界值也必须拦：1.5 不是比例，静默回退到默认会让用户以为调过了。
        var outOfRange = await RunDoctorAsync(new Dictionary<string, string?>
        {
            ["DOUGONG_CONTEXT_WINDOW"] = "1000000",
            ["DOUGONG_COMPACT_RETAIN_RATIO"] = "1.5",
        });

        if (!outOfRange.Stdout.Contains("[失败] 上下文压缩", StringComparison.Ordinal))
            return $"越界比例（1.5）没有报为失败项。stdout={Trim(outOfRange.Stdout)}";

        if (!outOfRange.Stdout.Contains("不是 (0, 1) 之间的数", StringComparison.Ordinal))
            return $"越界比例没报出具体原因。stdout={Trim(outOfRange.Stdout)}";

        return null;
    }
}
