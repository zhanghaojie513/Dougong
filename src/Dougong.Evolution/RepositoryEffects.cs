using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Preserve the semantics of Ruby library calls introduced in generated code.</summary>
public static class RepositoryEffects
{
    // Capture the exception already unwinding through ensure. Inside rescue, $!
    // refers to the cleanup failure instead, so a rethrow there masks the primary error.
    private static readonly Regex Cleanup = new(
        @"(?m)^( +)ensure\n\1  begin\n\1    (@\w+\.close)\n\1  rescue(?: StandardError)?\n\1    raise unless \$!\.nil\?\n\1  end$",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    public static string Restore(string source,string proposal)
    {
        var text=proposal;
        if(!source.Contains("pending_error",StringComparison.Ordinal) &&
           !text.Contains("pending_error",StringComparison.Ordinal))
            text=Cleanup.Replace(text,m=>
            {
                var indent=m.Groups[1].Value;
                return indent+"ensure\n"+indent+"  pending_error = $!\n"+
                    m.Value[(indent.Length+7)..].Replace("raise unless $!.nil?","raise unless pending_error",StringComparison.Ordinal);
            });
        foreach(Match init in Regex.Matches(source,@"(?m)^ +(@\w+) = (StringIO\.new|URI)(?: |\()"))
        {
            var field=init.Groups[1].Value;
            if(init.Groups[2].Value=="StringIO.new")
            {
                // StringIO#getbyte returns an integer, unlike read(1). A wrapper
                // named read_byte is not itself a method on StringIO.
                if(!text.Contains(field+" = ",StringComparison.Ordinal))
                    text=Regex.Replace(text,@"(?m)^( +)"+field+@"\.read_byte(?:\(\))?$","$1"+field+".getbyte");
            }
            else
            {
                // URI#host already includes IPv6 brackets. Only remove a redundant
                // wrapping operation on an unmodified local, never on #hostname.
                var pattern=@"(?m)^( +)(\w+) = "+field+@"\.host\n\1\2 = ""\[#\{\2\}\]"" if \2\.include\?\(['""]:['""]\)$";
                text=Regex.Replace(text,pattern,m=>m.Value.Split('\n')[0],RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            }
        }
        return text;
    }
}
