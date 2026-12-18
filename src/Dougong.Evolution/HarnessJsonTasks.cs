using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Opt-in, tool-free, lossless JSON transformations. Enrollment and replay require host consent.</summary>
public static class HarnessJsonTasks
{
    public const string Goal = "Semantic JSON equality, one raw JSON array or object, no Markdown or explanation. " +
        "Preserve every supplied string verbatim and in order. No fixed required field names.";
    public static HarnessServiceOptions Options(string directory, string configuration)
    {
        var baseline = new HarnessBundle("daily-json", [
            new(HarnessAssetKind.SystemPrompt, "main", "You are a helpful assistant. Follow the user's request."),
            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]))),
            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["json","reference"])))]);
        return new(directory, configuration, Goal, baseline,
            new("[\"a\",\"b\"]", ["[ \"a\", \"b\" ]"], ["[\"b\",\"a\"]","[]","\u0060\u0060\u0060json\n[\"a\",\"b\"]\n\u0060\u0060\u0060"]));
    }

    public static HarnessExample? Recognize(string input)
    {
        if (input.Length is 0 or > 16384) return null;
        var lines = input.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (lines.Length is < 3 or > 65) return null;
        var rows = lines[1..];
        if (rows.Any(x => x.Length is 0 or > 512 || x.Trim() != x || x.Any(char.IsControl))) return null;
        string reference;
        if (Regex.IsMatch(lines[0], @"^(?:请)?[把将]以下各行按原顺序转成字符串数组，只(?:输出|返回)\s*JSON\s*数组[。：]?$",RegexOptions.NonBacktracking))
            reference = JsonSerializer.Serialize(rows);
        else if (lines[0] == "请将以下键值对转成对象，所有值保留为字符串，只输出 JSON 对象。")
        {
            var fields = new Dictionary<string,string>();
            foreach (var row in rows)
            {
                var split = row.IndexOf('=');
                if (split < 1 || split == row.Length-1 || !fields.TryAdd(row[..split],row[(split+1)..])) return null;
            }
            reference = JsonSerializer.Serialize(fields);
        }
        else return null;
        var key = HarnessFiles.Hash(Encoding.UTF8.GetBytes(string.Join("\n", rows.Order(StringComparer.Ordinal))));
        return new(key,input,reference);
    }

    // No extraction from prose, no repair, no reserialization, no model-generated code.
    public static string? Unwrap(string text)
    {
        if (text.Length > 524288) return null;
        var s = text.Trim();
        var first = s.IndexOf('\n');
        if (first < 0 || !s.EndsWith("\n```",StringComparison.Ordinal) || first >= s.Length-4) return null;
        var header = s[..first].TrimEnd();
        if (header != "```" && !header.Equals("```json",StringComparison.OrdinalIgnoreCase)) return null;
        var body = s[(first+1)..^4].Trim();
        try
        {
            using var doc = JsonDocument.Parse(body,new JsonDocumentOptions { AllowDuplicateProperties=false });
            return doc.RootElement.ValueKind is JsonValueKind.Array or JsonValueKind.Object ? body : null;
        }
        catch (JsonException) { return null; }
    }
}
