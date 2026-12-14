using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Dougong.Evolution.Experiment;

internal static partial class HistoricalExperiment
{
    private const string SyntaxPolicyVersion = "precommit-csharp-syntax.v1";
    private sealed partial class RepairTool
    {
        private static object? CheckCandidateSyntax(string candidate, string retainedHash, bool enabled, CancellationToken ct)
        {
            if (!enabled) return null;
            var tree = CSharpSyntaxTree.ParseText(candidate, new CSharpParseOptions(LanguageVersion.Preview), cancellationToken: ct);
            var errors = tree.GetDiagnostics(ct).Where(d => d.Severity == DiagnosticSeverity.Error).Take(8).Select(d =>
            {
                var location = d.Location.GetLineSpan().StartLinePosition;
                return new { code = d.Id, candidateLine = location.Line + 1, candidateColumn = location.Character + 1, message = d.GetMessage(CultureInfo.InvariantCulture) };
            }).ToArray();
            return errors.Length == 0 ? null : new
            {
                error = "syntax-error", written = false, sourceHash = retainedHash, diagnostics = errors,
                hint = "No source changed; diagnostics refer to the candidate code. Fix the whole edit or combine dependent changes into one apply_edits transaction. Public verification is still required after editing.",
            };
        }
    }
}
