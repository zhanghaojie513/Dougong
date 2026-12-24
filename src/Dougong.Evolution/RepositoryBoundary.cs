using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Compile a single positional input contract into bounded, language-specific prologues.
/// Opt in only for synchronous JSON array/scalar APIs with matching argument order.</summary>
public static class RepositoryBoundary
{
    public static string[] Formats => ["i16","u16","i32","u32","safe","bool","text","copy"];
    public static string[] Shapes => ["scalar","vector","matrix","pairs","skip"];

    // A single explicit width is a constraint. Do not let a model widen it to
    // the runtime's safe-number range. Conflicting constraints require review.
    public static string? DeclaredFormat(string requirement)
    {
        var widths=Regex.Matches(requirement,@"\b(?<sign>unsigned|signed)[ -]+(?<bits>\d+)[ -]*bits?\b|\b(?<type>u?int)(?<bits>\d+)\b",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var formats=widths.Select(m=>
        {
            var unsigned=m.Groups["sign"].Value.Equals("unsigned",StringComparison.OrdinalIgnoreCase) ||
                         m.Groups["type"].Value.Equals("uint",StringComparison.OrdinalIgnoreCase);
            return (unsigned?"u":"i")+m.Groups["bits"].Value;
        }).Distinct().ToArray();
        if(formats.Length==0)return null;
        if(formats.Length!=1 || !Formats.Contains(formats[0]))
            throw new InvalidDataException("Mixed or unsupported integer widths require review.");
        return formats[0];
    }

    public static RepositoryRange[] Compile(string path,string source,IReadOnlySet<int> visible,
        string[] anchors,string[] shapes,string format)
    {
        if (!Formats.Contains(format) || shapes is not {Length:>=1 and <=8} ||
            shapes.All(x=>x=="skip") || shapes.Any(x=>!Shapes.Contains(x)))
            throw new InvalidDataException("Invalid boundary contract.");
        var py=path.EndsWith(".py",StringComparison.Ordinal);
        var lines=source.Split('\n');
        var edits=new List<RepositoryRange>();
        foreach(var (n,args) in Entries(path,source,visible,anchors))
        {
            if(args.Length!=shapes.Length)throw new InvalidDataException("Shape count must match argument count.");
            var head=lines[n-1];
            var indent=head[..(head.Length-head.TrimStart().Length)]+"    ";
            var body=Render(py,args,shapes,format);
            edits.Add(new(path,n,n,head+"\n"+string.Join("\n",body.Select(l=>indent+l))));
        }
        return edits.ToArray();
    }

    internal static IReadOnlyList<(int Number,string[] Args)> Entries(string path,string source,
        IReadOnlySet<int> visible,string[] anchors)
    {
        var py=path.EndsWith(".py",StringComparison.Ordinal);
        if(!py && !path.EndsWith(".js",StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported boundary language.");
        var lines=source.Split('\n');
        var entries=new List<(int,string[])>();
        var pattern=py ? @"^( *)def (\w+)\(([^()]*)\)(?: -> [^:]+)?:\s*$" :
            @"^( *)(?:var|let|const) (\w+)\s*=\s*(?:function\s*)?\(([^()]*)\)\s*(?:=>\s*)?\{\s*$";
        foreach(var n in visible.Order())
        {
            var head=lines[n-1];
            if(!anchors.Any(a=>head.Contains(a,StringComparison.Ordinal)))continue;
            var m=Regex.Match(head,pattern);
            if(!m.Success)continue;
            var args=m.Groups[3].Value.Split(',').Select(a=>a.Split(':','=')[0].Trim()).ToArray();
            if(py && args.FirstOrDefault()=="self")args=args[1..];
            if(args.Length is <1 or >8 || args.Any(a=>!Regex.IsMatch(a,@"^[a-zA-Z_]\w*$")) ||
               source.Contains("_dgWire",StringComparison.Ordinal) || n>=lines.Length)
                throw new InvalidDataException("Argument mismatch or reserved local.");
            var indent=m.Groups[1].Value+"    ";
            var first=n;
            while(first<lines.Length && string.IsNullOrWhiteSpace(lines[first]))first++;
            if(first==lines.Length || py && (!lines[first].StartsWith(indent,StringComparison.Ordinal) ||
                lines[first].TrimStart().StartsWith("\"\"\"",StringComparison.Ordinal) ||
                lines[first].TrimStart().StartsWith("'''",StringComparison.Ordinal)))
                throw new InvalidDataException("Unsupported method body.");
            entries.Add((n,args));
        }
        if(entries.Count==0 || entries.Select(e=>e.Item2.Length).Distinct().Count()!=1 ||
           anchors.Any(a=>!entries.Any(e=>lines[e.Item1-1].Contains(a,StringComparison.Ordinal))))
            throw new InvalidDataException("Require visible entry declarations with matching arity.");
        return entries;
    }

    private static IEnumerable<string> Render(bool py,string[] args,string[] shapes,string format)
    {
        var (lo,hi)=format switch
        {
            "i16"=>(-32768L,32767L),"u16"=>(0L,65535L),"i32"=>(-2147483648L,2147483647L),
            "u32"=>(0L,4294967295L),_=>(-9007199254740991L,9007199254740991L)
        };
        if(py)
        {
            yield return "def _dgWire(v):";
            if(format=="copy")yield return "    return v";
            else if(format=="text")yield return "    if type(v) is str: return v";
            else if(format=="bool")
            {
                yield return "    if type(v) is bool: return v";
                yield return "    if v in ('true', 'false'): return v == 'true'";
            }
            else
            {
                yield return "    if type(v) is str and len(v) <= 17 and v.isascii() and (v[1:] if v.startswith('-') else v).isdigit() and str(int(v)) == v:";
                yield return "        v = int(v)";
                yield return FormattableString.Invariant($"    if type(v) is int and {lo} <= v <= {hi}: return v");
            }
            if(format!="copy")yield return "    raise ValueError()";
            yield return "try:";
        }
        else
        {
            yield return "const _dgWire = v => {";
            if(format=="copy")yield return "    return v;";
            else if(format=="text")yield return "    if (typeof v === 'string') return v;";
            else if(format=="bool")
            {
                yield return "    if (typeof v === 'boolean') return v;";
                yield return "    if (v === 'true' || v === 'false') return v === 'true';";
            }
            else
            {
                yield return "    if (typeof v === 'string' && v.length <= 17 && String(Number(v)) === v) v = Number(v);";
                yield return FormattableString.Invariant($"    if (Number.isSafeInteger(v) && v >= {lo} && v <= {hi}) return v;");
            }
            if(format!="copy")yield return "    throw new TypeError();";
            yield return "};";
            yield return "try {";
        }
        for(int i=0;i<args.Length;i++)
        {
            var name=args[i];
            if(shapes[i]=="skip")continue;
            if(shapes[i]!="scalar")
                yield return py?$"    if type({name}) is not list: return None":$"    if (!Array.isArray({name})) return null;";
            if(shapes[i] is "matrix" or "pairs")
            {
                var width=shapes[i]=="pairs";
                yield return py ?
                    $"    if any(type(r) is not list{(width?" or len(r) != 2":"")} for r in {name}): return None" :
                    $"    if ({name}.some(r => !Array.isArray(r){(width?" || r.length !== 2":"")})) return null;";
            }
            var value=shapes[i] switch
            {
                "scalar"=>$"_dgWire({name})",
                "vector"=>py?$"[_dgWire(x) for x in {name}]":$"{name}.map(_dgWire)",
                _=>py?$"[[_dgWire(x) for x in r] for r in {name}]":$"{name}.map(r => r.map(_dgWire))"
            };
            yield return $"    {name} = {value}"+(py?"":";");
        }
        if(py) { yield return "except ValueError:"; yield return "    return None"; }
        else yield return "} catch (error) { if (!(error instanceof TypeError)) throw error; return null; }";
    }
}
