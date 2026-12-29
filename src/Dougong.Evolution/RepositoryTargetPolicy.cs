using System.Text.RegularExpressions;
using Site = Dougong.Evolution.RepositoryUpstream.Site;

namespace Dougong.Evolution;

/// <summary>
/// Selects a single target <see cref="Site"/> without guessing.
/// Uses exact name/path checks, declaration name and path word hits,
/// mention-order ranking, and explicit same-name / tie ambiguity guards.
/// A single distinct candidate allows pure natural-language descriptions.
/// </summary>
internal static class RepositoryTargetPolicy
{
    /// <summary>Detailed scoring evidence recorded for one candidate.</summary>
    public sealed record CandidateEvidence(
        Site Site,
        int InputOrder,
        bool ExactName,
        bool ExactPath,
        int NameHits,
        int NameTokenCount,
        bool NameFullCoverage,
        int PathHits,
        int FirstMentionIndex,
        bool IsPrivate = false,
        int SubjectHits = 0);

    /// <summary>True only when selection came from explicit identifier/path evidence or a sole candidate.</summary>
    internal static bool IsExplicitTargetReason(string reason) => reason is
        "single-candidate" or
        "exact-name" or
        "exact-name-disambiguated-by-path" or
        "exact-name-disambiguated-by-path-tokens" or
        "exact-path";

    /// <summary>Outcome of target selection; <see cref="Site"/> is null when selection refuses to guess.</summary>
    public sealed record TargetDecision(
        Site? Site,
        string Reason,
        IReadOnlyList<CandidateEvidence> Ranked);

    /// <summary>
    /// Selects the unique unambiguous target site for <paramref name="issue"/>,
    /// throwing <see cref="InvalidDataException"/> when no candidate matches or ambiguity remains.
    /// </summary>
    public static Site Select(IReadOnlyList<Site> candidates, string issue)
    {
        var decision = TrySelect(candidates, issue);
        return decision.Site ?? throw new InvalidDataException($"Target selection refused ({decision.Reason}).");
    }

    /// <summary>
    /// Evaluates <paramref name="candidates"/> against <paramref name="issue"/> without throwing on ambiguity or misses.
    /// </summary>
    public static TargetDecision TrySelect(IReadOnlyList<Site> candidates, string issue)
        => TrySelect(candidates, issue, null);

    /// <summary>
    /// Evaluates <paramref name="candidates"/> against <paramref name="issue"/> without throwing on ambiguity or misses.
    /// When lexical name/path matching finds zero evidence, optional dominant <paramref name="symptomHits"/>
    /// can nominate a single retrieval target without tightening the edit boundary.
    /// </summary>
    internal static TargetDecision TrySelect(
        IReadOnlyList<Site> candidates,
        string issue,
        IReadOnlyList<RepositorySymptoms.Hit>? symptomHits)
    {
        if (candidates is null || candidates.Count == 0)
            return new(null, "no-candidates", []);

        if (string.IsNullOrWhiteSpace(issue))
            return new(null, "empty-issue", []);

        var unique = Deduplicate(candidates);
        if (unique.Length == 1)
        {
            var only = new CandidateEvidence(unique[0], 0, false, false, 0, 0, false, 0, int.MaxValue, unique[0].Name.StartsWith('_'), 0);
            return new(unique[0], "single-candidate", [only]);
        }

        var subject=Regex.Split(issue,@"\b(?:before|without) (?:touching|changing|editing|modifying)\b",RegexOptions.IgnoreCase)[0];
        var issueWords = Terms(subject);
        var normalizedIssue = issue.Replace('\\', '/');
        var orderedTerms = ExtractOrderedTerms(issue);

        var scored = unique
            .Select((site, index) => Evaluate(site, index, issue, normalizedIssue, issueWords, orderedTerms))
            .OrderByDescending(e => e.ExactName)
            .ThenByDescending(e => e.ExactPath)
            .ThenByDescending(e => e.NameHits)
            .ThenByDescending(e => e.NameFullCoverage)
            .ThenByDescending(e => e.PathHits)
            .ThenByDescending(e => NameRatio(e))
            .ThenBy(e => e.FirstMentionIndex)
            .ThenBy(e => e.InputOrder)
            .ToArray();

        // 1. Explicit exact-identifier check.
        var exactNames = scored.Where(e => e.ExactName).ToArray();
        if (exactNames.Length == 1)
            return new(exactNames[0].Site, "exact-name", scored);

        if (exactNames.Length > 1)
        {
            var exactNameAndPath = exactNames.Where(e => e.ExactPath).ToArray();
            if (exactNameAndPath.Length == 1)
                return new(exactNameAndPath[0].Site, "exact-name-disambiguated-by-path", scored);

            var maxPathHits = exactNames.Max(e => e.PathHits);
            if (maxPathHits > 0)
            {
                var pathLeaders = exactNames.Where(e => e.PathHits == maxPathHits).ToArray();
                if (pathLeaders.Length == 1)
                    return new(pathLeaders[0].Site, "exact-name-disambiguated-by-path-tokens", scored);
            }

            var distinctNames = exactNames
                .Select(e => e.Site.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            return new(
                null,
                distinctNames == 1 ? "ambiguous-same-name" : "ambiguous-exact-names",
                scored);
        }

        // 2. Explicit path / filename check.
        var exactPaths = scored.Where(e => e.ExactPath).ToArray();
        if (exactPaths.Length == 1)
            return new(exactPaths[0].Site, "exact-path", scored);

        if (exactPaths.Length > 1)
            return new(null, "ambiguous-path", scored);

        // 3. Name + path word-hit ranking with strict ambiguity checks.
        var matched = scored.Where(e => e.NameHits > 0 || e.PathHits > 0).ToArray();
        if (matched.Length == 0)
        {
            if (symptomHits is { Count: > 0 })
            {
                var candidateSet = unique.ToHashSet();
                var inScope = symptomHits
                    .Where(h => candidateSet.Contains(h.Site) && double.IsFinite(h.Score) && h.Score > 0)
                    .GroupBy(h => h.Site)
                    .Select(g => g.OrderByDescending(h => h.Score).ThenByDescending(h => h.Coverage).First())
                    .OrderByDescending(h => h.Score)
                    .ThenByDescending(h => h.Coverage)
                    .ThenBy(h => h.Site.Path, StringComparer.Ordinal)
                    .ThenBy(h => h.Site.Line)
                    .ToArray();
                var preferred = inScope.Any(h => !h.Site.Name.StartsWith('_'))
                    ? inScope.Where(h => !h.Site.Name.StartsWith('_')).ToArray()
                    : inScope;
                if (preferred.Length > 0 && preferred[0].Coverage >= 2 &&
                    (preferred.Length == 1 || preferred[0].Score >= preferred[1].Score * 1.5))
                {
                    return new(preferred[0].Site, "ranked-by-symptoms", scored);
                }
            }
            return new(null, "no-target-evidence", scored);
        }

        // Without exact identifier or path evidence, a private helper must not
        // outrank matching public declarations.
        var rankedMatched = matched.Any(e => !e.IsPrivate)
            ? matched.Where(e => !e.IsPrivate).ToArray()
            : matched;

        if (rankedMatched.Length >= 2)
        {
            var first = rankedMatched[0];
            var second = rankedMatched[1];

            var sameNameTie =
                string.Equals(first.Site.Name, second.Site.Name, StringComparison.OrdinalIgnoreCase) &&
                first.NameHits == second.NameHits &&
                first.PathHits == second.PathHits;
            if (sameNameTie)
                return new(null, "ambiguous-same-name", scored);

            var scoreTie =
                first.NameFullCoverage == second.NameFullCoverage &&
                first.NameHits == second.NameHits &&
                first.PathHits == second.PathHits &&
                Math.Abs(NameRatio(first) - NameRatio(second)) < 1e-9;
            if (scoreTie)
                return new(null, "ambiguous-tie", scored);

            var competingSubject = rankedMatched.Skip(1).Any(other =>
                (first.NameHits == 0 || other.NameHits > 0) &&
                ((other.SubjectHits >= first.SubjectHits && other.PathHits > first.PathHits) ||
                 (first.NameFullCoverage && other.NameFullCoverage &&
                  other.SubjectHits >= first.SubjectHits &&
                  first.FirstMentionIndex == other.FirstMentionIndex)));
            if (competingSubject)
                return new(null, "ambiguous-tie", scored);
        }

        return new(rankedMatched[0].Site, "ranked-by-evidence", scored);
    }

    internal static HashSet<string> Phrases(string text)
    {
        var words=Regex.Matches(text,@"[a-zA-Z0-9]+").Select(m=>m.Value).ToArray();
        var phrases=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<words.Length;i++)
        {
            string phrase=words[i];
            for(int j=i+1;j<words.Length && j<i+6;j++)
            {
                phrase+=words[j];
                if(phrase.Length>=6)phrases.Add(phrase);
            }
        }
        return phrases;
    }

    private static HashSet<string> Terms(string text) => RepositoryDeclarationIndex.Words(text)
        .Select(w=>w.Length>=5?w.TrimEnd('e'):w).ToHashSet(StringComparer.Ordinal);

    private static Site[] Deduplicate(IReadOnlyList<Site> candidates)
    {
        var seen = new HashSet<(string Path, int Line, string Name)>();
        var unique = new List<Site>(candidates.Count);
        foreach (var site in candidates)
        {
            var key = (site.Path, site.Line, site.Name);
            if (seen.Add(key))
                unique.Add(site);
        }
        return [.. unique];
    }

    private static CandidateEvidence Evaluate(
        Site site,
        int inputOrder,
        string issue,
        string normalizedIssue,
        HashSet<string> issueWords,
        string[] orderedTerms)
    {
        var exactName = !string.IsNullOrWhiteSpace(site.Name) &&
            Regex.IsMatch(
                issue,
                $@"(?<![A-Za-z0-9_]){Regex.Escape(site.Name)}(?![A-Za-z0-9_])",
                RegexOptions.CultureInvariant);

        // A contiguous phrase is weaker than a literal identifier. A longer
        // sibling can carry an abbreviated modifier that the user specified.
        var phrase=Phrases(issue).Contains(site.Name.Replace("_",""));
        var normalizedPath = site.Path.Replace('\\', '/');
        var fileName = Path.GetFileName(normalizedPath);
        var exactPath =
            (normalizedPath.Length > 0 && ContainsPathToken(normalizedIssue, normalizedPath)) ||
            (fileName.Length > 0 && ContainsPathToken(normalizedIssue, fileName));

        var nameTokens = Terms(site.Name);
        var pathWithoutExtension = Path.ChangeExtension(normalizedPath, null) ?? normalizedPath;
        var pathTokens = Terms(pathWithoutExtension);

        var matchedNameTokens = nameTokens.Where(n=>issueWords.Contains(n) ||
            n.Length>=3 && nameTokens.Count(issueWords.Contains)>=2 && issueWords.Any(w=>w.Length>=n.Length+2 && w.StartsWith(n,StringComparison.Ordinal))).ToArray();
        var matchedPathTokens = pathTokens.Where(issueWords.Contains).ToArray();
        var subjectHits = matchedNameTokens.Union(matchedPathTokens, StringComparer.Ordinal).Count();
        if(phrase && matchedNameTokens.Length==nameTokens.Count)
            matchedNameTokens=[..matchedNameTokens,site.Name];
        var nameFullCoverage = nameTokens.Count > 0 && matchedNameTokens.Length >= nameTokens.Count;

        var firstMention = FirstMentionIndex(orderedTerms, matchedNameTokens, matchedPathTokens);

        return new CandidateEvidence(
            site,
            inputOrder,
            exactName,
            exactPath,
            matchedNameTokens.Length,
            nameTokens.Count+(phrase?1:0),
            nameFullCoverage,
            matchedPathTokens.Length,
            firstMention,
            site.Name.StartsWith('_'),
            subjectHits);
    }

    private static bool ContainsPathToken(string normalizedIssue, string pathOrFile)
        => Regex.IsMatch(
            normalizedIssue,
            $@"(?<![A-Za-z0-9_./-]){Regex.Escape(pathOrFile)}(?![A-Za-z0-9_/-]|\.[A-Za-z0-9_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string[] ExtractOrderedTerms(string issue)
        => Regex.Matches(issue.ToLowerInvariant(), @"[a-z0-9]+")
            .Select(m => m.Value)
            .ToArray();

    private static int FirstMentionIndex(
        string[] orderedTerms,
        string[] matchedNameTokens,
        string[] matchedPathTokens)
    {
        if (matchedNameTokens.Length == 0 && matchedPathTokens.Length == 0)
            return int.MaxValue;

        var targets = new HashSet<string>(matchedNameTokens, StringComparer.OrdinalIgnoreCase);
        targets.UnionWith(matchedPathTokens);

        for (int i = 0; i < orderedTerms.Length; i++)
        {
            if (targets.Contains(orderedTerms[i]) || Terms(orderedTerms[i]).Overlaps(targets))
                return i;
        }

        return int.MaxValue;
    }

    private static double NameRatio(CandidateEvidence evidence)
        => evidence.NameTokenCount == 0
            ? 0d
            : (double)evidence.NameHits / evidence.NameTokenCount;
}
