using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    private static readonly Regex CompilerLocation=new(@"(?<file>[^\r\n]*?\.cs)\((?<line>\d+),(?<column>\d+)\):\s*error\s+(?<code>CS\d+):",RegexOptions.CultureInvariant);
    private static async Task<object> DiagnosticContextAsync(RepairState state,string snapshot,string output,CancellationToken ct)
    {
        var hash=Program.Hash(snapshot);
        if(Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work,state.TargetFile),ct))!=hash)
            return new{status="stale-source",sourceHash=hash};
        var documents=new List<(string Name,string Source,SyntaxNode Root)>{(state.TargetFile,snapshot,CSharpSyntaxTree.ParseText(snapshot,cancellationToken:ct).GetRoot(ct))};
        foreach(var file in state.SupportFiles)
        {
            if(file!=Path.GetFileName(file))continue;
            var text=await File.ReadAllTextAsync(Path.Combine(state.Work,file),ct);
            documents.Add((file,text,CSharpSyntaxTree.ParseText(text,cancellationToken:ct).GetRoot(ct)));
        }
        var diagnostics=new List<object>();var snippets=new List<object>();var symbols=new List<string>();
        var seenDiagnostics=new HashSet<string>();var usedLines=new HashSet<string>();int linesUsed=0,charactersUsed=0,omittedLongLines=0;
        void AddSnippet(string file,string source,int first,int last,string reason)
        {
            var lines=CSharpSyntaxTree.ParseText(source,cancellationToken:ct).GetText(ct).Lines;
            first=Math.Max(1,first);last=Math.Min(lines.Count,last);
            var selected=new List<string>();int start=0,end=0;
            for(int n=first;n<=last&&linesUsed<100;n++)
            {
                if(lines[n-1].Span.Length>500){omittedLongLines++;continue;}
                if(charactersUsed+lines[n-1].Span.Length+12>12000)break;
                if(!usedLines.Add(file+":"+n))continue;
                charactersUsed+=lines[n-1].Span.Length+12;
                if(start==0)start=n;end=n;selected.Add(n+": "+lines[n-1]);linesUsed++;
            }
            if(selected.Count>0)snippets.Add(new{file,sourceHash=Program.Hash(source),startLine=start,endLine=end,reason,content=string.Join("\n",selected)});
        }
        void Symbol(string? name){if(!string.IsNullOrWhiteSpace(name)&&symbols.Count<6&&!symbols.Contains(name,StringComparer.Ordinal))symbols.Add(name);}
        foreach(Match m in CompilerLocation.Matches(output))
        {
            var file=Path.GetFileName(m.Groups["file"].Value.Trim());
            var doc=documents.FirstOrDefault(d=>d.Name==file);if(doc.Source is null)continue;
            if(!int.TryParse(m.Groups["line"].Value,out var line)||!int.TryParse(m.Groups["column"].Value,out var col))continue;
            var text=doc.Root.SyntaxTree.GetText(ct);if(line<1||line>text.Lines.Count||col<1||col>text.Lines[line-1].Span.Length+1)continue;
            var code=m.Groups["code"].Value;var id=file+":"+line+":"+col+":"+code;if(!seenDiagnostics.Add(id)||diagnostics.Count>=4)continue;
            diagnostics.Add(new{file,line,column=col,code});AddSnippet(file,doc.Source,line-3,line+3,"compiler-location");
            var token=doc.Root.FindToken(Math.Min(text.Lines[line-1].Start+col-1,Math.Max(0,doc.Source.Length-1)));
            var ancestors=token.Parent?.AncestorsAndSelf().ToArray()??[];
            foreach(var node in ancestors.TakeWhile(n=>n is not TypeDeclarationSyntax))
            {
                if(node is ObjectCreationExpressionSyntax creation)Symbol(creation.Type.DescendantTokens().LastOrDefault(t=>t.IsKind(SyntaxKind.IdentifierToken)).ValueText);
                if(node is InvocationExpressionSyntax call)Symbol(call.Expression.DescendantTokens().LastOrDefault(t=>t.IsKind(SyntaxKind.IdentifierToken)).ValueText);
                if(node is ConstructorDeclarationSyntax ctor)Symbol(ctor.Identifier.ValueText);
                if(node is MethodDeclarationSyntax method)Symbol(method.Identifier.ValueText);
            }
            if(ancestors.OfType<ClassDeclarationSyntax>().FirstOrDefault(c=>c.ParameterList is not null) is {} primary)Symbol(primary.Identifier.ValueText);
            if(token.IsKind(SyntaxKind.IdentifierToken))Symbol(token.ValueText);
        }
        // Syntactic matches only: no claim that all same-spelling tokens resolve to the same symbol.
        foreach(var symbol in symbols)
        foreach(var doc in documents)
        {
            var matches=doc.Root.DescendantTokens().Where(t=>t.IsKind(SyntaxKind.IdentifierToken)&&t.ValueText==symbol)
                .OrderBy(t=>t.Parent is ConstructorDeclarationSyntax or MethodDeclarationSyntax or TypeDeclarationSyntax?0:1).Take(8);
            foreach(var token in matches)
            {
                int line=doc.Root.SyntaxTree.GetLineSpan(token.Span,ct).StartLinePosition.Line+1;
                AddSnippet(doc.Name,doc.Source,line-2,line+4,"identifier-match:"+symbol);
            }
        }
        if(Program.Hash(await File.ReadAllTextAsync(Path.Combine(state.Work,state.TargetFile),ct))!=hash)
            return new{status="stale-source",sourceHash=hash};
        return new{status=diagnostics.Count==0?"no-allowed-source-location":"available",sourceHash=hash,diagnostics,symbols,snippets,linesReturned=linesUsed,lineLimit=100,charactersReturned=charactersUsed,characterLimit=12000,omittedLongLines,relation="syntactic identifier matches; verify meaning before editing"};
    }
}
