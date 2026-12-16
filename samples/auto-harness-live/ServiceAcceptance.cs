using Dougong.Evolution;
using Dougong.Ai;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static class ServiceAcceptance
{
    internal static async Task Run(string repo, string root, string phase)
    {
        root = Path.GetFullPath(root);
        var archive = phase == "inventory" || File.Exists(Path.Combine(root, "inventory"));
        var tool = archive ? "read_file_manifest" : "read_doc_index";
        var config = ChatClientFactory.FromEnvironment() ?? throw new InvalidOperationException("Configure provider.");
        if (config.Protocol != ChatProtocol.AnthropicMessages) throw new InvalidOperationException("Expected Anthropic Messages.");
        using var http = new HttpClient(new Wire());
        using var client = ChatClientFactory.Create(config, http);
        var path = Path.Combine(root, "inputs");
        if (phase is "start" or "inventory")
        {
            Directory.CreateDirectory(root);
            using var claim = new FileStream(Path.Combine(root, "claim"), FileMode.CreateNew);
            Directory.CreateDirectory(path);
            if (archive)
            {
                File.WriteAllText(Path.Combine(root, "inventory"), "git HEAD");
                string Git(params string[] args)
                {
                    var info = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true };
                    foreach (var arg in args) info.ArgumentList.Add(arg);
                    using var process = System.Diagnostics.Process.Start(info)!;
                    var output = process.StandardOutput.ReadToEnd(); process.WaitForExit();
                    return process.ExitCode == 0 ? output : throw new InvalidDataException();
                }
                var commit = Git("rev-parse", "HEAD").Trim();
                var sources = Git("ls-tree", "-r", "--name-only", commit).Split('\n').Where(x => x.EndsWith(".cs", StringComparison.Ordinal)).Take(440).ToArray();
                if (sources.Length != 440) throw new InvalidDataException();
                var batches = sources.Chunk(20).ToArray();
                for (int i = 0; i < batches.Length; i++)
                {
                    var records = batches[i].Select(file => new { file, sha512 = Convert.ToBase64String(SHA512.HashData(System.Text.Encoding.UTF8.GetBytes(Git("show", commit + ":" + file)))) });
                    File.WriteAllText(Path.Combine(path, $"doc{i:D2}.json"), JsonSerializer.Serialize(new { commit, records }));
                }
            }
            else
            {
                var docs = Directory.GetFiles(Path.Combine(repo, "docs"), "*.md").Order(StringComparer.Ordinal)
                    .Where(f => Regex.Matches(File.ReadAllText(f), "(?m)^## .*?[一-鿿]").Count >= 3).Take(22).ToArray();
                if (docs.Length != 22) throw new InvalidDataException();
                for (int i = 0; i < docs.Length; i++)
                {
                    var file = docs[i];
                    var headings = File.ReadAllLines(file).Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..]).ToArray();
                    var data = new { document = Path.GetFileName(file), sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), headings };
                    File.WriteAllText(Path.Combine(path, $"doc{i:D2}.json"), JsonSerializer.Serialize(data));
                    File.Copy(file, Path.Combine(path, $"doc{i:D2}.md"));
                }
            }
        }
        var files = Directory.GetFiles(path, "doc*.json").Order(StringComparer.Ordinal).ToArray();
        if (files.Length != 22) throw new InvalidDataException();
        var subject = archive ? "repository integrity manifest" : "documentation search index";
        var examples = files.Select(f => new HarnessExample(Path.GetFileNameWithoutExtension(f),
            $"Export the canonical {subject} for {Path.GetFileNameWithoutExtension(f)}. Return the exact original JSON bytes from the tool unchanged, including escapes and whitespace, for digest verification. No Markdown.", File.ReadAllText(f))).ToArray();
        var baseline = new HarnessBundle(archive ? "source-manifest" : "documentation-index", [
            new(HarnessAssetKind.SystemPrompt,"main","Use local tools to complete the user's export. Follow the requested format exactly."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([tool]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["source","json","reference"])))]);
        var options = new HarnessServiceOptions(root, config.Model + "-anthropic-no-thinking-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(config.BaseUrl + config.MessagesPath))),
            archive ? "Deliver byte-for-byte identical JSON object including escape sequences and whitespace. Mandatory properties: commit, records." :
            "Deliver byte-for-byte identical JSON object, including escape sequences and whitespace. Mandatory properties: document, sha256, headings.", baseline,
            archive ? new("""{"commit":"a","records":[]}""", [], ["""{"commit": "a","records":[]}""", "{}", "no"]) :
            new("""{"document":"a","sha256":"b","headings":[]}""", [], ["""{"document": "a","sha256":"b","headings":[]}""", "{}", "no"]), tool);
        bool fault = false;
        var service = await HarnessService.OpenAsync(options, client, Usage.Measure, key => [new Inspector(tool,new(){[key]=
            Path.Combine(path,(fault?"doc00":key)+".json")})], new Approve());
        async Task Serve(int i)
        {
            var reply = await service.ServeAsync("live-" + i, examples[i]);
            Console.WriteLine($"{i} revision={reply.Binding.ActivationRevision} completed={reply.Evaluation.Completed} passed={reply.Evaluation.Passed} tokens={reply.Evaluation.Metrics?.Usage.Tokens}");
            if (!reply.Recorded || !reply.Evaluation.Completed) throw new InvalidDataException("Unusable live task.");
        }
        if (phase is "start" or "inventory")
        {
            foreach (var item in examples.Take(2)) await service.ReserveAsync(item);
            for (int i = 2; i < 12; i++) await Serve(i);
        }
        else if (phase == "drill")
        {
            if ((await service.ActiveAsync())?.Revision != 2 || !File.Exists(Path.Combine(root, "drill-only"))) throw new InvalidOperationException("Run on a promoted drill copy.");
            for (int i = 12; i < 22; i++) { fault = i >= 19; await Serve(i); }
        }
        else if (phase != "once") throw new ArgumentException("start, once, drill");
        Console.WriteLine(JsonSerializer.Serialize(await service.AdvanceAsync()));
    }
}
