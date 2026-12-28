using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Partition visible coordinates before schema generation. Each selectable
/// ID denotes one immutable slice. A client cannot choose its own end coordinate.</summary>
internal sealed class RepositoryEditUnits
{
    internal sealed record Slice(string First,string Last);
    internal Dictionary<string,Slice> Slices {get;}=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> display=new(StringComparer.Ordinal);

    internal RepositoryEditUnits(IReadOnlyList<(string Path,int Line,string Text)> rows,
        Dictionary<string,int> targets)
    {
        var ids=targets.ToDictionary(t=>t.Value-1,t=>t.Key);
        for(int i=0;i<rows.Count;i++)
        {
            var first=rows[i];
            var start=i;
            // Declarations retain their original single-line protection in the
            // block compiler. No span can consume decorators or another declaration.
            if(first.Path.EndsWith(".py",StringComparison.Ordinal) && !Declaration.IsMatch(first.Text))
            {
                var stack=new Stack<char>();
                while(Continues(rows[i].Text,stack) && i+1<rows.Count &&
                    rows[i+1].Path==first.Path && rows[i+1].Line==rows[i].Line+1 &&
                    !Declaration.IsMatch(rows[i+1].Text))
                    i++;
            }
            var id=ids[start];
            if(i!=start)
            {
                var body=string.Join("\n",Enumerable.Range(start,i-start+1).Select(n=>ids[n]));
                id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)).AsSpan(0,4));
                if(targets.ContainsKey(id))throw new InvalidDataException("Ambiguous edit unit.");
            }
            if(!Slices.TryAdd(id,new(ids[start],ids[i])))throw new InvalidDataException("Duplicate edit unit.");
            display[ids[start]]=id;
            for(int n=start+1;n<=i;n++)display[ids[n]]="        ";
        }
    }

    private static readonly Regex Declaration=new(@"^\s*(?:@|(?:async +)?(?:class|def)\b)");

    private static bool Continues(string text,Stack<char> stack)
    {
        char quote='\0';
        for(int i=0;i<text.Length;i++)
        {
            var c=text[i];
            if(quote!='\0')
            {
                if(c=='\\')i++;
                else if(c==quote)quote='\0';
                continue;
            }
            if(c=='#')return stack.Count>0;
            if(c is '\'' or '"')quote=c;
            else if(c is '(' or '[' or '{')stack.Push(c switch{'('=>')','['=>']',_=>'}'});
            else if(c is ')' or ']' or '}')
            {
                if(!stack.TryPop(out var close) || close!=c)return false;
            }
        }
        return quote=='\0' && (stack.Count>0 || text.EndsWith('\\'));
    }

    internal string Render(string prompt)=>Regex.Replace(prompt,@"(?m)^[A-F0-9]{8}(?=\|)",
        m=>display.GetValueOrDefault(m.Value,m.Value));
}
