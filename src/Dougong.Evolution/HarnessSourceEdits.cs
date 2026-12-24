using System.Text;

namespace Dougong.Evolution;

public sealed record HarnessSourceFileEdit(string Path, string Content);

/// <summary>Converts explicit generated file contents to a canonical diff against pinned host text.
/// The host owns paths and hunk coordinates; generated code is never repaired or inferred.</summary>
public static class HarnessSourceEdits
{
    public static string CreatePatch(SdkPatchSource source, IReadOnlyList<HarnessSourceFileEdit> edits)
        => CreatePatch(source,edits,false);

    internal static string CreatePatch(SdkPatchSource source,IReadOnlyList<HarnessSourceFileEdit> edits,bool localContext)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(edits); SdkPatchRules.Commit(source.BaseCommit);
        if (edits.Count is < 1 or > 16 || edits.Any(e => e is null || e.Content is null ||  e.Content.Contains('\0'))
            || edits.Select(e => e.Path).Distinct(StringComparer.Ordinal).Count() != edits.Count) throw new InvalidDataException("Invalid source edits.");
        var patch = new StringBuilder();
        foreach (var edit in edits.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            SdkPatchRules.Path(edit.Path);
            if (!source.Files.TryGetValue(edit.Path, out var before)) throw new InvalidDataException("Edit outside captured source.");
            if (edit.Content.Length > 65536 && before.Length <= 65536)
                throw new InvalidDataException("Oversized replacement.");
            if (before == edit.Content) continue;
            static string[] Lines(string text) => text.Length == 0 ? [] : (text.EndsWith('\n') ? text[..^1] : text).Split('\n');
            var oldLines = Lines(before); var newLines = Lines(edit.Content);
            if (before.Length > 65536 || localContext)
            {
                // Keep full-context anchors around the changed span. The limit applies
                // to the replacement hunk even when the pinned source is larger.
                int first=0, suffix=0;
                while(first<Math.Min(oldLines.Length,newLines.Length) && oldLines[first]==newLines[first])first++;
                if(before.EndsWith('\n')==edit.Content.EndsWith('\n'))
                    while(suffix<Math.Min(oldLines.Length,newLines.Length)-first &&
                          oldLines[^(suffix+1)]==newLines[^(suffix+1)])suffix++;
                if(first==Math.Min(oldLines.Length,newLines.Length) && oldLines.Length==newLines.Length)first--;
                int from=Math.Max(0,first-3), tail=Math.Max(0,suffix-3);
                if(newLines[first..(newLines.Length-suffix)].Sum(x=>x.Length+1L)>65536)
                    throw new InvalidDataException("Oversized replacement hunk.");
                patch.Append($"diff --git a/{edit.Path} b/{edit.Path}\n--- a/{edit.Path}\n+++ b/{edit.Path}\n")
                    .Append($"@@ -{from+1},{oldLines.Length-from-tail} +{(newLines.Length==0?0:from+1)},{newLines.Length-from-tail} @@\n");
                void Emit(string[] lines,int start,int stop,char prefix,string text)
                {
                    for(int i=start;i<stop;i++)
                    {
                        patch.Append(prefix).Append(lines[i]).Append('\n');
                        if(i==lines.Length-1 && !text.EndsWith('\n'))patch.Append("\\ No newline at end of file\n");
                    }
                }
                Emit(oldLines,from,first,' ',before);
                Emit(oldLines,first,oldLines.Length-suffix,'-',before);
                Emit(newLines,first,newLines.Length-suffix,'+',edit.Content);
                Emit(oldLines,oldLines.Length-suffix,oldLines.Length-tail,' ',before);
                continue;
            }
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
