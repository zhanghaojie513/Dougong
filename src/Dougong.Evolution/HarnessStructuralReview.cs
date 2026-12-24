using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Derive diagnostics only from explicitly shareable behavior. No private labels enter synthesis.</summary>
internal static class HarnessStructuralReview
{
    // Mutate a public rectangle only when the contract explicitly rejects incomplete cells.
    internal static HarnessBehavior? PartialCell(string spec, HarnessBehavior example)
    {
        if (!spec.Contains("not a valid size",StringComparison.OrdinalIgnoreCase) ||
            !spec.Contains("INVALID",StringComparison.Ordinal) ||
            !Regex.IsMatch(spec,@"(?i)each cell is [^\n]{1,100}columns wide[^\n]{1,100}\([2-9]x[2-9]\)") ||
            example.Input.ValueKind!=JsonValueKind.Array || example.Input.GetArrayLength()==0) return null;
        var rows=example.Input.EnumerateArray().ToArray();
        if (rows.Any(r=>r.ValueKind!=JsonValueKind.String || r.GetString()!.Length==0 ||
            r.GetString()!.Length!=rows[0].GetString()!.Length)) return null;
        return example with { Input=JsonSerializer.SerializeToElement(rows.Select(r=>r.GetString()+" ")),
            Expected=JsonSerializer.SerializeToElement("INVALID") };
    }

    // Infer a linear fixed-width report only after observing the same record once and twice.
    internal static HarnessBehavior? Scale(IReadOnlyList<HarnessBehavior> rows)
    {
        static string[]? Lines(JsonElement value) => value.ValueKind == JsonValueKind.Array &&
            value.EnumerateArray().All(x=>x.ValueKind==JsonValueKind.String)
            ? value.EnumerateArray().Select(x=>x.GetString()!).ToArray() : null;
        foreach (var row in rows)
        {
            if (Lines(row.Input) is not [var record] || record.Length>256 ||
                Lines(row.Expected) is not {Length: >=3 and <=16} report || !report[0].Contains('|')) continue;
            var twice = rows.FirstOrDefault(t=>Lines(t.Input) is [var a,var b] && a==record && b==record);
            if (twice == null) continue;
            string[]? Multiply(int factor)
            {
                var result = new List<string>{report[0]};
                var columns = report[0].Split('|');
                if (columns.Length<3 || report[0].Length>256) return null;
                foreach (var line in report.Skip(1))
                {
                    var cells = line.Split('|');
                    if (cells.Length!=columns.Length || cells[0].Length!=columns[0].Length) return null;
                    for (int i=1;i<cells.Length;i++)
                    {
                        var text=cells[i];
                        if (text.Length!=columns[i].Length || !int.TryParse(text.Trim(),NumberStyles.None,
                            CultureInfo.InvariantCulture,out var number) || number>99) return null;
                        int width=text.TrimEnd().Length;
                        var value=(number*factor).ToString(CultureInfo.InvariantCulture);
                        if (value.Length>=width) return null;
                        cells[i]=value.PadLeft(width).PadRight(text.Length);
                    }
                    result.Add(string.Join('|',cells));
                }
                return result.ToArray();
            }
            if (Multiply(2) is not {} doubled || !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(doubled),twice.Expected)
                || Multiply(7) is not {} larger || !larger.Skip(1).Any(l=>Regex.IsMatch(l,"[0-9]{2}"))) continue;
            return new(row.Module,JsonSerializer.SerializeToElement(Enumerable.Repeat(record,7)),
                JsonSerializer.SerializeToElement(larger)){Relation="fixed-width-scale-v1"};
        }
        return null;
    }

    // Fit both row shifts and both assignments of opposite edges. An ambiguous fit supplies no draft.
    internal static string? Grid(IReadOnlyList<HarnessBehavior> rows,CancellationToken ct)
    {
        if (rows.Count<6 || rows.Any(t=>t.Expected.ValueKind!=JsonValueKind.String ||
            t.Input.ValueKind!=JsonValueKind.Array || t.Input.GetArrayLength() is <1 or >48 ||
            t.Input.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String || x.GetString()!.Length>160))) return null;
        var outcomes=rows.Select(t=>t.Expected.GetString()!).Distinct().ToArray();
        if (outcomes.Length!=3 || !outcomes.Contains("") ||
            outcomes.Any(x=>x.Length!=0 && !Regex.IsMatch(x,"^[a-zA-Z]$"))) return null;
        var tokens=outcomes.Where(x=>x.Length>0).ToArray();
        foreach (var t in rows)
        {
            var board=t.Input.EnumerateArray().Select(x=>x.GetString()!).ToArray();
            if (board.Select((s,i)=>s.Length-s.TrimStart().Length==i && s.Trim().Length==board[0].Length &&
                Regex.IsMatch(s.Trim(),@"^[.A-Za-z]( [ .A-Za-z])*\z")).Any(valid=>!valid)) return null;
        }
        var name=rows[0].Module[..^3];
        var fits=new List<string>();
        foreach (var shift in new[]{-1,1})
        foreach (var horizontal in tokens)
        {
            var vertical=tokens.Single(t=>t!=horizontal);
            var code=$$"""
                function {{name}}(lines) {
                  const g=lines.map(s=>s.trim().split(/\s+/)), h=g.length, w=g[0].length;
                  function path(mark,across) {
                    const q=[], seen=new Set();
                    function push(r,c) {
                      if(r<0||c<0||r>=h||c>=w||g[r][c]!==mark||seen.has(r*w+c)) return;
                      seen.add(r*w+c); q.push([r,c]);
                    }
                    for(let i=0;i<(across?h:w);i++) push(across?i:0,across?0:i);
                    for(let i=0;i<q.length;i++) {
                      const [r,c]=q[i];
                      if(across?c===w-1:r===h-1) return true;
                      push(r,c-1); push(r,c+1);
                      for(const d of [-1,1]) { push(r+d,c); push(r+d,c+d*{{shift}}); }
                    }
                    return false;
                  }
                  return path('{{horizontal}}',true)?'{{horizontal}}':path('{{vertical}}',false)?'{{vertical}}':'';
                }
                """;
            var files=new Dictionary<string,string>{{rows[0].Module,code}};
            if (rows.All(t=>HarnessProjectCatalog.Pass(files,t,ct))) fits.Add(code);
        }
        return fits.Count==1 ? fits[0] : null;
    }

    // Only public observations reach this formatter. Preserve the first mismatch even
    // when an input or output is too large to return in a tool message.
    internal static string Diagnostic(HarnessBehavior row, string detail)
    {
        static string Clip(string s,int count) => s.Length<=count ? s : s[..(count/2)]+"…"+s[^(count/2)..];
        var expected=row.Expected.GetRawText();
        const string prefix="Actual JSON: ";
        if (!detail.StartsWith(prefix,StringComparison.Ordinal))
            return $"input={Clip(row.Input.GetRawText(),240)} expected={Clip(expected,160)} {Clip(detail,140)}";
        var actual=detail[prefix.Length..];
        int i=0;
        while (i<Math.Min(actual.Length,expected.Length) && actual[i]==expected[i]) i++;
        int start=Math.Max(0,i-32);
        string Window(string s) => s.Substring(start,Math.Min(144,s.Length-start));
        return $"input={Clip(row.Input.GetRawText(),240)} JSON excerpts from offset {start}: expected={Window(expected)} actual={Window(actual)}";
    }

    internal static HarnessBehavior[] Contrasts(IEnumerable<HarnessBehavior> rows)
    {
        var selected = new List<HarnessBehavior>();
        int available=950;
        foreach (var row in rows.OrderByDescending(t=>t.Relation!=null)
            .ThenBy(t=>t.Input.GetRawText().Length+t.Expected.GetRawText().Length))
        {
            int size=row.Input.GetRawText().Length+row.Expected.GetRawText().Length;
            if (size>available || selected.Any(t=>JsonElement.DeepEquals(t.Expected,row.Expected))) continue;
            selected.Add(row with { Relation=null });
            available-=size;
            if (selected.Count==3) break;
        }
        return selected.ToArray();
    }
}
