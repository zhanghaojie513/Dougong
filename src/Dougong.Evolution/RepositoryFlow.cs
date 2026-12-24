using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Lower a model-selected I/O invariant at visible statement landmarks.
/// No generated identifiers, operators or code are taken from the model.</summary>
public static class RepositoryFlow
{
    public static string[] Operations => ["write_all","read_exact","own_bytes","detach_queue","close_both","detach_handle","stage_record","rewind_read"];

    // A declaration identifies the whole operation, not a single sink call.
    public static bool MethodScope(IEnumerable<string> anchors) =>
        anchors.All(a=>Regex.IsMatch(a.TrimStart(),@"^def (?:read|skip|write)\w*"));

    public static string MethodOperation(IEnumerable<string> anchors)
    {
        var kinds=anchors.Select(a=>Regex.Match(a.TrimStart(),@"^def (read|skip|write)").Groups[1].Value.Replace("skip","read",StringComparison.Ordinal)).Distinct().ToArray();
        return kinds switch
        {
            ["read"]=>"rewind_read",
            ["write"]=>"stage_record",
            _=>throw new InvalidDataException("A method transaction must have one direction.")
        };
    }

    public static RepositoryRange[] Compile(string path,string code,IReadOnlySet<int> shown,string[] anchors,string operation,bool optInCounts,bool preserveFailure=true)
    {
        var py=path.EndsWith(".py",StringComparison.Ordinal);
        var rb=path.EndsWith(".rb",StringComparison.Ordinal);
        var js=path.EndsWith(".js",StringComparison.Ordinal);
        if(!Operations.Contains(operation) || !(py || rb || js) || code.Contains("_dgIO",StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported or conflicting flow.");
        var lines=code.Split('\n');
        var result=new List<RepositoryRange>();
        string Line(int n)
        {
            if(n<1 || n>lines.Length || !shown.Contains(n))throw new InvalidDataException("Hidden statement.");
            return lines[n-1];
        }
        foreach(var n in shown.Order())
        {
            var line=Line(n);
            var text=line.Trim();
            if(!anchors.Any(a=>line.Contains(a,StringComparison.Ordinal)) || text.StartsWith('#') || text.StartsWith("//",StringComparison.Ordinal))continue;
            if(operation=="detach_queue" && result.Count>0)continue;
            var indent=line[..(line.Length-line.TrimStart().Length)];
            void Put(string body,int length=1)
            {
                for(int i=0;i<length;i++)Line(n+i);
                result.Add(new(path,n,n+length-1,string.Join("\n",body.Split('\n').Select(x=>indent+x))));
            }
            switch(operation)
            {
                case "stage_record" or "rewind_read" when py || rb:
                    result.Add(Transaction(path,lines,n,shown,py,operation=="stage_record",optInCounts,preserveFailure));
                    break;
                case "write_all" when py || rb:
                {
                    var inline=rb && text.StartsWith("def ",StringComparison.Ordinal) && text.Contains("; ") && text.EndsWith(" end",StringComparison.Ordinal);
                    var call=inline?text[(text.IndexOf(';')+2)..^4]:text;
                    var m=Regex.Match(call,@"^([@\w.]+)\.write\((.+)\)(?: unless (\w+)\.empty\?)?$");
                    var append=Regex.Match(call,@"^(\w+) << (\w+)$");
                    if(rb && append.Success)m=append;
                    if(!m.Success)throw new InvalidDataException("Expected a standalone write.");
                    var sink=m.Groups[1].Value;
                    var payload=m.Groups[2].Value;
                    var body=py?PythonWrite(sink,payload,optInCounts):RubyWrite(sink,payload,optInCounts);
                    if(rb && m.Groups.Count>3 && m.Groups[3].Success)
                        body="unless "+m.Groups[3].Value+".empty?\n  "+body.Replace("\n","\n  ")+"\nend";
                    if(inline)body=text[..text.IndexOf(';')]+"\n  "+body.Replace("\n","\n  ")+"\nend";
                    Put(body);
                    break;
                }
                case "read_exact" when py || rb:
                {
                    var guard=py ? Regex.Match(text,@"^if ([\w.]+\.read\(\w+\)) == ([\w.]+):$") : Match.Empty;
                    if(guard.Success)text="_dgIO_value = "+guard.Groups[1].Value;
                    var m=Regex.Match(text,@"^(?:(\w+) = )?([@\w.]+)\.read\((\w+)\)$");
                    if(!m.Success)throw new InvalidDataException("Expected a simple binary read.");
                    var lhs=m.Groups[1].Value;
                    var reader=m.Groups[2].Value;
                    var count=m.Groups[3].Value;
                    if(py && lhs.Length==0)throw new InvalidDataException("Require read assignment.");
                    Put(py ?
                        $"_dgIO_buf = bytearray()\nwhile len(_dgIO_buf) < {count}:\n    _dgIO_part = {reader}.read({count} - len(_dgIO_buf))\n    if not _dgIO_part:\n        _dgIO_buf.clear()\n        break\n    _dgIO_buf.extend(_dgIO_part)\n{lhs} = bytes(_dgIO_buf)"+(guard.Success?"\nif _dgIO_value == "+guard.Groups[2].Value+":":"") :
                        $"_dgIO_buf = +''.b\nwhile _dgIO_buf.bytesize < {count}\n  _dgIO_part = {reader}.read({count} - _dgIO_buf.bytesize)\n" +
                        (lhs.Length==0?"  raise EOFError if _dgIO_part.nil? || _dgIO_part.empty?":"  if _dgIO_part.nil? || _dgIO_part.empty?\n    _dgIO_buf.clear\n    break\n  end")+
                        "\n  _dgIO_buf << _dgIO_part.b\nend\n"+(lhs.Length==0?"":lhs+" = ")+"_dgIO_buf");
                    break;
                }
                case "own_bytes" when js && Regex.IsMatch(text,@"^this\.\w+\.push\(\w+\);$"):
                    Put(Regex.Replace(text,@"\.push\((\w+)\)",".push(Buffer.from($1))"));
                    break;
                case "own_bytes" when rb && Regex.IsMatch(text,@"force_binary_encoding\(\w+\)"):
                    Put(Regex.Replace(text,@"force_binary_encoding\((\w+)\)","force_binary_encoding($1.dup)"));
                    break;
                case "detach_queue" when js || rb:
                {
                    // Move the trailing reset before the first external call, outside any callback guard.
                    var k=n+1;
                    while(k<=n+16 && !Regex.IsMatch(Line(k).Trim(),js?@"^this\.\w+ = \[\];$":@"^@\w+ = [\w.]+$"))k++;
                    if(k>n+16 || !Line(k).StartsWith(indent,StringComparison.Ordinal) || Line(k).TrimStart()!=Line(k)[indent.Length..])throw new InvalidDataException("No nearby queue reset.");
                    if(js && !Regex.IsMatch(Line(k+1).Trim(),@"^this\.\w+ = 0;$"))throw new InvalidDataException("No size reset.");
                    if(js && (!shown.Contains(k+1) || !text.StartsWith("if (this.",StringComparison.Ordinal)))throw new InvalidDataException("Missing callback guard.");
                    if(rb && (!text.Contains(".write(",StringComparison.Ordinal) || text.Contains(Line(k).Trim().Split(' ')[0],StringComparison.Ordinal)))
                        throw new InvalidDataException("Cannot clear a referenced payload.");
                    var length=js?2:1;
                    result.Add(new(path,n,n,string.Join("\n",lines[(k-1)..(k-1+length)])+"\n"+line));
                    result.Add(new(path,k,k+length-1,""));
                    break;
                }
                case "close_both" when py || rb:
                {
                    var close=Line(n+1).Trim();
                    if(!Regex.IsMatch(text,@"^[\w.]+(?:\(\))?$") || !Regex.IsMatch(close,@"^[@\w.]+\.close(?:\(\))?$"))
                        throw new InvalidDataException("Expected adjacent finalization and close.");
                    Put(py?$"try:\n    {text}\nexcept BaseException:\n    try:\n        {close}\n    except Exception:\n        pass\n    raise\nelse:\n    {close}" :
                        $"begin\n  {text}\nrescue Exception\n  begin\n    {close}\n  rescue StandardError\n    nil\n  end\n  raise\nelse\n  {close}\nend",2);
                    break;
                }
                case "detach_handle" when py || rb:
                {
                    var m=Regex.Match(Line(n+1).Trim(),@"^([@\w.]+) = (None|nil)$");
                    if(!m.Success || !text.Contains(m.Groups[1].Value,StringComparison.Ordinal))throw new InvalidDataException("Expected handle clear.");
                    var field=m.Groups[1].Value;
                    Put($"_dgIO_saved = {field}\n{Line(n+1).Trim()}\n{text.Replace(field,"_dgIO_saved")}",2);
                    break;
                }
                default:throw new InvalidDataException("Operation not supported at this site.");
            }
        }
        if(result.Count==0 || anchors.Any(a=>!result.Any(e=>Line(e.Start-(operation is "stage_record" or "rewind_read"?1:0)).Contains(a,StringComparison.Ordinal))))
            throw new InvalidDataException("No matching executable statement.");
        return result.ToArray();
    }

    // Preserve the original codec, including its validation and dispatch to
    // nested methods. Only the fully visible body may be wrapped.
    private static RepositoryRange Transaction(string path,string[] lines,int start,IReadOnlySet<int> shown,bool py,bool output,bool counted,bool preserveFailure)
    {
        var header=lines[start-1];
        var indent=header[..(header.Length-header.TrimStart().Length)];
        var unit=py?"    ":"  ";
        var pad=indent+unit;
        if(!Regex.IsMatch(header.Trim(),output?@"^def write\w*\(":@"^def (?:read|skip)\w*(?:\(|$)") ||
           py && !header.TrimEnd().EndsWith(':'))throw new InvalidDataException("Not a codec entry point.");
        var end=start;
        while(end<lines.Length)
        {
            if(!shown.Contains(end+1))throw new InvalidDataException("Unwitnessed method boundary.");
            var line=lines[end];
            if(!string.IsNullOrWhiteSpace(line) && !line.StartsWith(pad,StringComparison.Ordinal))break;
            end++;
        }
        if(!py && (end>=lines.Length || lines[end]!=indent+"end"))throw new InvalidDataException("Incomplete method.");
        while(end>start && string.IsNullOrWhiteSpace(lines[end-1]))end--;
        if(end==start)throw new InvalidDataException("No body.");
        var body=lines[start..end];
        if(output && body.Any(l=>Regex.IsMatch(l,@"^\s*(return|yield|break|next)\b")))
            throw new InvalidDataException("Cannot commit across an early exit.");
        var nested=string.Join("\n",body.Select(l=>string.IsNullOrWhiteSpace(l)?"":unit+l[pad.Length..]));
        var source=string.Join("\n",lines);
        var stream=output?"writer":"reader";
        var local=py?"self._"+stream:"@"+stream;
        var slot=source.Contains(local+" = "+stream,StringComparison.Ordinal)?local:py?"self.trans":"@trans";
        string text;
        if(output)
        {
            var commit=counted
                ? (py?PythonWrite("_dgIO_target","_dgIO_tmp.getvalue()",true):RubyWrite("_dgIO_target","_dgIO_tmp.string",true))
                : (py?"_dgIO_target.write(_dgIO_tmp.getvalue())":"_dgIO_target.write(_dgIO_tmp.string)");
            text=py?
                $"from io import BytesIO as _dgIO_Buffer\n_dgIO_target = {slot}\n_dgIO_tmp = _dgIO_Buffer()\n{slot} = _dgIO_tmp\ntry:\n{nested}\nfinally:\n    {slot} = _dgIO_target\n{commit}" :
                $"require 'stringio'\n_dgIO_target = {slot}\n_dgIO_tmp = StringIO.new(+''.b)\n{slot} = _dgIO_tmp\nbegin\n{nested}\nensure\n  {slot} = _dgIO_target\nend\n{commit}";
        }
        else
        {
            text=py?
                $"_dgIO_src = {slot}\n_dgIO_pos = None\ntry:\n    _dgIO_pos = _dgIO_src.tell()\nexcept Exception:\n    pass\ntry:\n{nested}\nexcept Exception:\n    if _dgIO_pos is not None:\n        try:\n            _dgIO_src.seek(_dgIO_pos)\n        except Exception:\n            pass\n    raise" :
                $"_dgIO_src = {slot}\n_dgIO_pos = _dgIO_src.tell rescue nil\nbegin\n{nested}\nrescue StandardError\n  begin\n    _dgIO_src.seek(_dgIO_pos) unless _dgIO_pos.nil?\n  rescue StandardError\n    nil\n  end\n  raise\nend";
        }
        if(!output && !preserveFailure)
            text=text.Replace("except Exception:\n            pass","except Exception:\n            raise",StringComparison.Ordinal)
                     .Replace("rescue StandardError\n    nil","rescue StandardError\n    raise",StringComparison.Ordinal);
        return new(path,start+1,end,string.Join("\n",text.Split('\n').Select(l=>l.Length==0?"":pad+l)));
    }

    private static string PythonWrite(string sink,string payload,bool optIn)
    {
        var branch=optIn?$"if not getattr({sink}, 'write_returns_count', False):\n    {sink}.write(_dgIO_data)\nelse:\n":"";
        var loop=$"""
            _dgIO_pos = 0
            while _dgIO_pos < len(_dgIO_data):
                _dgIO_size = {sink}.write(_dgIO_data[_dgIO_pos:])
                if _dgIO_builtins.type(_dgIO_size) is not _dgIO_builtins.int or not 0 < _dgIO_size <= len(_dgIO_data) - _dgIO_pos:
                    raise IOError("invalid write progress")
                _dgIO_pos += _dgIO_size
            """;
        return $"import builtins as _dgIO_builtins\n_dgIO_data = {payload}\n"+branch+(optIn?"    "+loop.Replace("\n","\n    "):loop);
    }

    private static string RubyWrite(string sink,string payload,bool optIn)
    {
        var loop=$"""
            _dgIO_pos = 0
            while _dgIO_pos < _dgIO_data.bytesize
              _dgIO_left = _dgIO_data.bytesize - _dgIO_pos
              _dgIO_size = {sink}.write(_dgIO_data.byteslice(_dgIO_pos, _dgIO_left))
              raise IOError, 'invalid write progress' unless _dgIO_size.is_a?(Integer) && _dgIO_size.between?(1, _dgIO_left)
              _dgIO_pos += _dgIO_size
            end
            _dgIO_pos
            """;
        if(optIn)loop=$"if {sink}.respond_to?(:write_returns_count) && {sink}.write_returns_count\n  "+
            loop.Replace("\n","\n  ")+$"\nelse\n  {sink}.write(_dgIO_data)\nend";
        return $"_dgIO_data = {payload}\n"+loop;
    }
}
