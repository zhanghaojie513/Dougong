using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;

namespace Dougong.Evolution;

/// <summary>Review the complete JavaScript module without executing it.
/// Reject new syntax errors, discarded computations and dangling references
/// to removed locals in uniquely matched functions. This is a conservative
/// preflight and does not replace behavior checks or prove semantic equivalence.</summary>
public static class RepositoryJavaScriptReview
{
    /// <exception cref="InvalidDataException">A source regression was detected.</exception>
    public static void Validate(string original,string proposed)
    {
        ILookup<string,BlockStatement> oldBodies;
        try { oldBodies=Functions(original); }
        catch(Exception e) when(e is SyntaxErrorException or InvalidDataException) { return; } // Unsupported syntax still goes through the isolated checker.
        ILookup<string,BlockStatement> newBodies;
        try { newBodies=Functions(proposed); }
        catch(SyntaxErrorException ex) { throw new InvalidDataException("Invalid JavaScript after applying edits.",ex); }

        foreach(var matches in oldBodies)
        {
            if(matches.Count()!=1 || newBodies[matches.Key].Count()!=1)continue;
            var before=matches.Single();
            var after=newBodies[matches.Key].Single();
            if(original[before.Range.Start..before.Range.End]==proposed[after.Range.Start..after.Range.End])continue;
            if(after.Body.Count==1 && after.Body[0] is ReturnStatement { Argument: Literal } &&
               before.Body.OfType<ReturnStatement>().Any(r=>r.Argument!=null && r.Argument is not Literal))
                throw new InvalidDataException("Computed result replaced with a constant.");

            // A type tag cannot retain any variation between two inputs of
            // the same type. Require review when it replaces a traversal.
            if(after.Body.Count==1 && after.Body[0] is ReturnStatement { Argument: {} expression } &&
               before.Body.Any(s=>s is ForInStatement or ForOfStatement or ForStatement or WhileStatement) &&
               Regex.IsMatch(proposed[expression.Range.Start..expression.Range.End],
                   @"^(?:typeof\b\s*\(?\s*[\w$]+\s*\)?|Object\.prototype\.toString\.call\(\s*[\w$]+\s*\))$"))
                throw new InvalidDataException("Traversal replaced with a type tag.");
            // Reject replacing a collection of indexed values with the
            // corresponding names alone. Such a rewrite preserves the loop
            // but silently discards all variation between same-shaped records.
            foreach(var loop in before.Body.OfType<ForInStatement>())
            {
                if(loop.Right is not Identifier obj)continue;
                var variable=loop.Left.DescendantNodes().OfType<Identifier>().FirstOrDefault();
                if(variable==null)continue;
                var key=Regex.Escape(variable.Name);
                var target=Regex.Escape(obj.Name);
                var body=original[loop.Body.Range.Start..loop.Body.Range.End];
                var access=@"\b"+target+@"\s*\[\s*"+key+@"\s*\]";
                if(!Regex.IsMatch(body,@"\.push\(\s*"+access+@"\s*\)"))continue;
                foreach(var updated in after.Body.OfType<ForInStatement>())
                {
                    if(updated.Right is not Identifier other || other.Name!=obj.Name ||
                       !updated.Left.DescendantNodes().OfType<Identifier>().Any(x=>x.Name==variable.Name))continue;
                    var changed=proposed[updated.Body.Range.Start..updated.Body.Range.End];
                    if(Regex.IsMatch(changed,@"\.push\(\s*"+key+@"\s*\)") && !Regex.IsMatch(changed,access))
                        throw new InvalidDataException("Indexed values replaced with property names.");
                }
            }
            var removed=Bindings(before).Except(Bindings(after)).ToHashSet(StringComparer.Ordinal);
            if(removed.Count>0 && after.DescendantNodes().OfType<Identifier>().Any(i=>removed.Contains(i.Name)))
                throw new InvalidDataException("Removed local binding is still referenced.");
        }
    }

    private static IEnumerable<string> Bindings(BlockStatement body) =>
        body.Body.OfType<VariableDeclaration>().SelectMany(d=>d.Declarations.ToArray())
            .Select(d=>d.Id).OfType<Identifier>().Select(i=>i.Name);

    private static ILookup<string,BlockStatement> Functions(string code)
    {
        var module=new Parser().ParseModule(code);
        foreach(var branch in module.DescendantNodes().OfType<SwitchStatement>())
        {
            var labels=new HashSet<string>(StringComparer.Ordinal);
            foreach(var arm in branch.Cases)
                if(arm.Test is StringLiteral literal && !labels.Add(literal.Value))
                    throw new InvalidDataException("Duplicate switch label.");
        }
        var blocks=module.DescendantNodes().Select(node=>node switch {
            FunctionDeclaration f=>f.Body,
            FunctionExpression f=>f.Body,
            _=>null
        }).OfType<BlockStatement>();
        return blocks.ToLookup(body=>{
            var end=body.Range.Start;
            var start=code.LastIndexOf('\n',end)+1;
            return code[start..end].Trim();
        },StringComparer.Ordinal);
    }
}
