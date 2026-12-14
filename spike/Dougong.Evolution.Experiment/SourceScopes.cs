using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dougong.Evolution.Experiment;
internal static partial class HistoricalExperiment
{
    // Syntactic ownership/location facts only. No semantic compilation, execution or pass claim.
    private static object SourceScopes(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source); var root = tree.GetRoot();
        var declarations = root.DescendantNodes().Where(n => n is TypeDeclarationSyntax or MethodDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax or VariableDeclaratorSyntax).Select(n => new
        {
            Name = n switch { TypeDeclarationSyntax t => t.Identifier.ValueText, MethodDeclarationSyntax m => m.Identifier.ValueText, ConstructorDeclarationSyntax c => c.Identifier.ValueText,
                PropertyDeclarationSyntax p => p.Identifier.ValueText, VariableDeclaratorSyntax v => v.Identifier.ValueText, _ => "" },
            Kind = n.Kind().ToString(), OwnerType = string.Join(".", n.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText)),
            OwnerMethod = n.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText,
            StartLine = tree.GetLineSpan(n.Span).StartLinePosition.Line + 1, EndLine = tree.GetLineSpan(n.Span).EndLinePosition.Line + 1,
        }).ToArray();
        return new { SourceHash = Program.Hash(source), Declarations = declarations.Take(40), Truncated = declarations.Length > 40,
            ScopeOnly = true, CompilationGuarantee = false };
    }
}
