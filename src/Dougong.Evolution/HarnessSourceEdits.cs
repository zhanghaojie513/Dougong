using System.Text;

namespace Dougong.Evolution;

public sealed record HarnessSourceFileEdit(string Path, string Content);

/// <summary>Converts explicit generated file contents to a canonical diff against pinned host text.
/// The host owns paths and hunk coordinates; generated code is never repaired or inferred.</summary>
public static class HarnessSourceEdits
{
    public static string CreatePatch(SdkPatchSource source, IReadOnlyList<HarnessSourceFileEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(edits); SdkPatchRules.Commit(source.BaseCommit);
        if (edits.Count is < 1 or > 16 || edits.Any(e => e is null || e.Content is null || e.Content.Length > 65536 || e.Content.Contains('\0'))
            || edits.Select(e => e.Path).Distinct(StringComparer.Ordinal).Count() != edits.Count) throw new InvalidDataException("Invalid source edits.");
        var patch = new StringBuilder();
        foreach (var edit in edits.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            SdkPatchRules.Path(edit.Path);
            if (!source.Files.TryGetValue(edit.Path, out var before)) throw new InvalidDataException("Edit outside captured source.");
            if (before == edit.Content) continue;
            static string[] Lines(string text) => text.Length == 0 ? [] : (text.EndsWith('\n') ? text[..^1] : text).Split('\n');
            var oldLines = Lines(before); var newLines = Lines(edit.Content);
            patch.Append("diff --git a/").Append(edit.Path).Append(" b/").Append(edit.Path).Append('\n')
                .Append("--- a/").Append(edit.Path).Append('\n').Append("+++ b/").Append(edit.Path).Append('\n')
                .Append("@@ -").Append(oldLines.Length == 0 ? 0 : 1).Append(',').Append(oldLines.Length)
                .Append(" +").Append(newLines.Length == 0 ? 0 : 1).Append(',').Append(newLines.Length).Append(" @@\n");
            void AppendLines(string[] lines, string text, char prefix)
            {
                foreach (var line in lines) patch.Append(prefix).Append(line).Append('\n');
                if (lines.Length > 0 && !text.EndsWith('\n')) patch.Append("\\ No newline at end of file\n");
            }
            AppendLines(oldLines, before, '-'); AppendLines(newLines, edit.Content, '+');
        }
        var result = patch.ToString();
        if (result.Length == 0 || Encoding.UTF8.GetByteCount(result) > 262144) throw new InvalidDataException("Empty or oversized canonical patch.");
        return result;
    }
}
