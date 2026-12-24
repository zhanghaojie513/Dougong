using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Conservative check for a single arithmetic return whose only edits
/// wrap lines or parenthesize a product already evaluated before addition.</summary>
public static class RepositoryExpressionReview
{
    internal static string? Trace(string[] code)
    {
        for(var pos=0;pos<code.Length;pos++)
        {
            var write=Regex.Match(code[pos],@"^\s*([\w.]+)\[(\w+)\]\s*=\s*\w+\(([^()]+)\)");
            if(!write.Success)continue;
            var index=write.Groups[2].Value;
            var args=write.Groups[3].Value.Split(',').Select(a=>a.Trim()).ToArray();
            if(!args.Contains(index))continue;
            var hint=$"Check {write.Groups[1].Value}: {index} is used both as an address and a raw argument. Use stored data, not offsets.";
            var scope=code.Take(pos).Reverse().TakeWhile(l=>!l.TrimStart().StartsWith("def ")).ToArray();
            var loop=Array.FindIndex(scope,l=>Regex.IsMatch(l,@"^\s*while\b.*\b"+index+@"\b"));
            if(loop<0 || !code.Skip(pos+1).TakeWhile(l=>!l.TrimStart().StartsWith("def "))
                .Any(l=>Regex.IsMatch(l,@"^\s*"+index+@"\s*(?:[+-]?=)[^=]")))return hint;
            foreach(var prior in scope.Skip(loop+1))
            {
                var store=Regex.Match(prior,@"^\s*([\w.]+)\["+index+@"\]\s*=\s*(\w+)\s*$");
                if(!store.Success || !args.Contains(store.Groups[2].Value))continue;
                var data=store.Groups[1].Value;
                var original=store.Groups[2].Value;
                var target=write.Groups[1].Value;
                return hint+$"""
                     At loop entry {data}[{index}] equals {original}.
                    Trace a second iteration with two unequal stored values:
                    {data}[old] = A, {data}[current] = B. {original} is still A and {index} is now current.
                    In the recomputation, read {data}[{index}] (B). Never initialize the recomputed state from {original} (A).
                    Use previously computed {target} entries for disjoint subintervals.
                    Walk backward from the last unprocessed position and skip each covered interval in a single jump.
                    No linear scans, slices or nested expensive queries. Verify both increases and decreases.
                    """;
            }
            return hint;
        }
        return null;
    }

    public static bool IsCosmetic(string before,string after)
    {
        const string arithmetic=@"\A[ \t]*return[ \t]+(?<expr>[\w.()*/+ \t\r\n-]+)\z";
        static string? Read(string text)
        {
            var m=Regex.Match(text.TrimEnd(),arithmetic);
            if(!m.Success)return null;
            var expr=m.Groups["expr"].Value;
            if(Regex.IsMatch(expr,@"\w\s+\w|\*\s+\*|/\s+/|\b(?:return|if|else|and|or|not|in|is|yield|await)\b"))return null;
            var depth=0;
            foreach(var c in expr)
            {
                if(c=='(')depth++;
                if(c==')')depth--;
                if(depth<0 || c=='\n' && depth==0)return null;
            }
            if(depth!=0)return null;
            return Regex.Replace(Regex.Replace(expr,@"\s+",""),
                @"(?<=\+)\((\w+\*\w+)\)(?=[+/)]|$)","$1");
        }
        return Read(before) is {} old && old==Read(after);
    }
}
