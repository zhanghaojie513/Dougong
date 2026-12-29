using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Host- or policy-pinned declaration boundary (1-based inclusive line span).</summary>
public sealed record SdkDeclarationScope(string Path, string Name, int StartLine, int EndLine);

/// <summary>Enforces declaration-level edit boundaries for coordinated repairs and patch validation.</summary>
internal static class RepositoryEditBoundary
{
    internal sealed record Resolution(SdkDeclarationScope[] Allowed, string Mode, string? SelectedName);

    private static readonly Regex ExplicitTargetPattern = new(
        @"`([A-Za-z_]\w*)(?:\(\s*(?:[A-Za-z_*]\w*(?:\s*,\s*[A-Za-z_*]\w*)*)?\s*\))?`|(?i:\b(?:def|function|class|method|fn)\b)\s+([A-Za-z_]\w*)\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex PyDeclStart = new(
        @"^(?:@|(?:async\s+)?(?:def|class)\b|if\s+__name__\s*==)",
        RegexOptions.CultureInvariant);
    private static readonly Regex DiffFileHeader = new(
        @"^diff --git a/(.+) b/(.+)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex DiffHunkHeader = new(
        @"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@",
        RegexOptions.CultureInvariant);

    /// <summary>Computes the 1-based inclusive declaration span for a site in its pinned source.</summary>
    internal static SdkDeclarationScope ComputeSpan(RepositoryUpstream.Site site, string source)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(source);
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        if (site.Line < 1 || site.Line > lines.Length)
            throw new InvalidDataException($"Declaration line out of range: {site.Path}:{site.Line}.");
        var header = lines[site.Line - 1];
        if (!header.Contains(site.Name, StringComparison.Ordinal))
            throw new InvalidDataException($"Declaration drift at {site.Path}:{site.Line} for {site.Name}.");

        var isPy = site.Path.EndsWith(".py", StringComparison.Ordinal);
        var start = site.Line;
        var end = isPy ? ComputePythonEnd(lines, start) : ComputeBraceEnd(lines, start);
        return new(site.Path, site.Name, start, end);
    }

    private static int ComputePythonEnd(string[] lines, int startLine)
    {
        var lo = startLine - 1;
        var baseIndent = LeadingSpaces(lines[lo]);
        var lastContent = startLine;
        var inDoc = false;

        for (var i = lo + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            if (inDoc || trimmed.StartsWith("\"\"\"", StringComparison.Ordinal) || trimmed.StartsWith("'''", StringComparison.Ordinal))
            {
                var quote = trimmed.Contains("\"\"\"", StringComparison.Ordinal) ? "\"\"\"" : "'''";
                if (Regex.Matches(line, Regex.Escape(quote)).Count % 2 == 1)
                    inDoc = !inDoc;
                lastContent = i + 1;
                continue;
            }

            var indent = LeadingSpaces(line);
            var codeTrimmed = RepositoryInvariant.StripCodeNoise(line).Trim();
            if (indent <= baseIndent && codeTrimmed.StartsWith(')') && codeTrimmed.EndsWith(':'))
            {
                lastContent = i + 1;
                continue;
            }
            if (indent <= baseIndent && !trimmed.StartsWith('#'))
                break;

            if (baseIndent == 0 && PyDeclStart.IsMatch(line))
                break;

            lastContent = i + 1;
        }

        return lastContent;
    }

    private static int ComputeBraceEnd(string[] lines, int startLine)
    {
        var lo = startLine - 1;
        var depth = 0;
        var opened = false;
        char quote = '\0';
        var inBlockComment = false;

        for (var i = lo; i < lines.Length; i++)
        {
            var line = lines[i];
            for (var cIdx = 0; cIdx < line.Length; cIdx++)
            {
                var c = line[cIdx];
                var next = cIdx + 1 < line.Length ? line[cIdx + 1] : '\0';

                if (inBlockComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inBlockComment = false;
                        cIdx++;
                    }
                    continue;
                }

                if (quote != '\0')
                {
                    if (c == '\\')
                    {
                        cIdx++;
                        continue;
                    }
                    if (c == quote)
                        quote = '\0';
                    continue;
                }

                if (c == '/' && next == '/')
                    break;
                if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    cIdx++;
                    continue;
                }
                if (c is '\'' or '"' or '`')
                {
                    quote = c;
                    continue;
                }

                if (c == '{')
                {
                    depth++;
                    opened = true;
                }
                else if (c == '}' && opened)
                {
                    depth--;
                    if (depth == 0)
                        return i + 1;
                }
            }
        }

        return lines.Length;
    }

    private static int LeadingSpaces(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
            count++;
        return count;
    }

    /// <summary>
    /// Resolves allowed declaration scopes.
    /// Precedence: host-pinned explicitScopes > explicit multi-target names in issue >
    /// RepositoryTargetPolicy.Select(issue, sites) > sole candidate site.
    /// </summary>
    internal static Resolution Resolve(
        string issue,
        RepositoryUpstream.Site[] sites,
        IReadOnlyDictionary<string, string> files,
        IReadOnlyList<SdkDeclarationScope>? explicitScopes = null)
    {
        if (explicitScopes is { Count: > 0 })
            return new(explicitScopes.ToArray(), "host-explicit", null);

        if (sites.Length == 0)
            throw new InvalidDataException("No candidate declaration sites.");

        sites = sites.DistinctBy(s => (s.Path, s.Line, s.Name)).ToArray();

        // Do not turn a preservation clause into edit authorization.
        var protectedSites = new HashSet<RepositoryUpstream.Site>();
        var preservationPattern = @"(?i)\b(?:without\s+(?:touching|changing|editing|modifying)|do\s+not\s+(?:touch|change|edit|modify)|preserv(?:e|ing)|leave\s+unchanged|(?:keep|leave)(?=\s+[^.;!?,\n]+?\s+(?:untouched|unchanged|intact)\b))\b[^.;!?,\n]*";
        issue = Regex.Replace(issue, preservationPattern,
            clause =>
            {
                var named = FindExplicitTargets(clause.Value, sites, allowBareCall: false);
                if (named.Length == 0) return clause.Value;
                protectedSites.UnionWith(named);
                return " ";
            }).Trim(' ',',',';','.');
        if (protectedSites.Count > 0)
        {
            if (FindExplicitTargets(issue,sites).Any(protectedSites.Contains))
                throw new InvalidDataException("Conflicting edit and preservation targets.");
            sites=sites.Where(s=>!protectedSites.Contains(s)).ToArray();
            if(sites.Length==0)throw new InvalidDataException("No editable declaration remains.");
        }
        if (sites.Length == 1)
            return new([ComputeSpan(sites[0], files[sites[0].Path])], "sole-site", sites[0].Name);

        var explicitTargets = FindExplicitTargets(Regex.Replace(issue, preservationPattern, " "), sites);
        if (explicitTargets.Length == 1)
        {
            var named = explicitTargets[0];
            return new([ComputeSpan(named,files[named.Path])], "policy-single-target", named.Name);
        }
        if (explicitTargets.Length >= 2)
        {
            var scopes = explicitTargets
                .Select(s => ComputeSpan(s, files[s.Path]))
                .ToArray();
            return new(scopes, "explicit-multi-target", null);
        }

        var decision = RepositoryTargetPolicy.TrySelect(sites, issue);
        // An ordinary word can be an exact lexical hit without identifying a
        // declaration. Only code-shaped references can narrow the edit set.
        if (decision.Site is not null &&
            decision.Reason == "exact-path")
        {
            if (!files.TryGetValue(decision.Site.Path, out var source))
                throw new InvalidDataException($"Selected site file is not captured: {decision.Site.Path}.");
            return new([ComputeSpan(decision.Site, source)], "policy-single-target", decision.Site.Name);
        }

        // Heuristic lexical ranking or ambiguity must not hard-lock out sibling candidates.
        // The first submission can identify ONE of the host's ranked declarations, never a set of them.
        return new(sites.Select(s=>ComputeSpan(s,files[s.Path])).ToArray(),"single-choice",decision.Site?.Name);
    }

    internal static RepositoryUpstream.Site[] FindExplicitTargets(string issue, RepositoryUpstream.Site[] sites, bool allowBareCall = true)
    {
        var explicitlyQuoted = new HashSet<string>(StringComparer.Ordinal);
        // A standalone command names its entire object. A word inside a
        // longer symptom sentence has no such guarantee.
        var directive = Regex.Match(issue, @"^\s*(?i:fix|edit|update)\s+([A-Za-z_]\w*)[.!]?\s*\z");
        if (directive.Success)
            explicitlyQuoted.Add(directive.Groups[1].Value);
        foreach (Match m in ExplicitTargetPattern.Matches(issue))
        {
            var name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            explicitlyQuoted.Add(name);
        }

        var matched = sites.Where(s =>
        {
            if (explicitlyQuoted.Contains(s.Name) ||
                Regex.IsMatch(issue, @"\b"+Regex.Escape(s.Name)+@"\(\)") ||
                (allowBareCall && Regex.IsMatch(issue, @"\b"+Regex.Escape(s.Name)+@"\(\s*(?!e?s\s*\))(?:[A-Za-z_*]\w*(?:\s*=\s*[\w.'""-]+)?(?:\s*,\s*[A-Za-z_*]\w*(?:\s*=\s*[\w.'""-]+)?)*)\s*\)")))
                return true;
            // Require a distinctive identifier (snake_case or mixed case) to avoid matching ordinary English words.
            var isDistinctive = s.Name.Contains('_') ||
                                Regex.IsMatch(s.Name, @"[a-z][A-Z]");
            return isDistinctive && Regex.IsMatch(issue, @"\b" + Regex.Escape(s.Name) + @"\b", RegexOptions.CultureInvariant);
        }).DistinctBy(s => (s.Path, s.Line, s.Name)).ToArray();

        if (matched.Select(s=>s.Name).Distinct().Count()==matched.Length)return matched;
        if (matched.Select(s=>s.Name).Distinct().Count()==1)
        {
            var pinned=matched.Where(s=>Regex.IsMatch(issue.Replace('\\','/'),
                @"(?<![\w./-])"+Regex.Escape(s.Path)+@"(?![\w/-]|\.\w)")).ToArray();
            if(pinned.Length==1)return pinned;
        }
        return [];
    }

    /// <summary>Verifies every edit range falls strictly within a single allowed declaration boundary.</summary>
    internal static void ValidateEdits(
        IReadOnlyList<RepositoryRange> edits,
        IReadOnlyList<SdkDeclarationScope> allowed)
    {
        if (allowed.Count == 0)
            throw new InvalidDataException("No allowed declaration boundaries.");
        if (edits.Count == 0)
            throw new InvalidDataException("No edits to validate.");

        foreach (var edit in edits)
        {
            if (edit.Start < 1 || edit.End < edit.Start)
                throw new InvalidDataException($"Invalid edit range {edit.Path}:{edit.Start}-{edit.End}.");

            var enclosing = allowed.FirstOrDefault(d =>
                string.Equals(d.Path, edit.Path, StringComparison.Ordinal) &&
                edit.Start >= d.StartLine &&
                edit.End <= d.EndLine);

            if (enclosing is null)
            {
                var touchesAny = allowed.Any(d =>
                    string.Equals(d.Path, edit.Path, StringComparison.Ordinal) &&
                    edit.Start <= d.EndLine && edit.End >= d.StartLine);
                throw new InvalidDataException(touchesAny
                    ? $"Edit crosses declaration boundary at {edit.Path}:{edit.Start}-{edit.End}."
                    : $"Edit targets disallowed declaration or neighbor at {edit.Path}:{edit.Start}-{edit.End}.");
            }
        }
    }

    /// <summary>
    /// Validates a zero-context unified diff (<c>git diff -U0</c>) against allowed declaration boundaries.
    /// Returns null when all hunks stay strictly inside allowed declarations, otherwise a rejection reason.
    /// </summary>
    internal static string? ValidatePatchDiff(string unifiedDiff, IReadOnlyList<SdkDeclarationScope> allowed)
    {
        if (allowed.Count == 0)
            return "No allowed declaration boundaries.";

        string? currentPath = null;
        var sawHunk = false;

        foreach (var rawLine in unifiedDiff.ReplaceLineEndings("\n").Split('\n'))
        {
            var fileMatch = DiffFileHeader.Match(rawLine);
            if (fileMatch.Success)
            {
                currentPath = fileMatch.Groups[2].Value;
                if (!allowed.Any(d => string.Equals(d.Path, currentPath, StringComparison.Ordinal)))
                    return $"Patch modifies file without allowed declarations: {currentPath}.";
                continue;
            }

            if (rawLine.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var path = rawLine[4..];
                if (path.StartsWith("b/", StringComparison.Ordinal))
                    path = path[2..];
                if (path != "/dev/null")
                    currentPath = path;
                continue;
            }

            var hunkMatch = DiffHunkHeader.Match(rawLine);
            if (!hunkMatch.Success)
                continue;

            if (currentPath is null)
                return "Diff hunk missing file path.";

            sawHunk = true;
            var oldStart = int.Parse(hunkMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var oldCount = hunkMatch.Groups[2].Success
                ? int.Parse(hunkMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)
                : 1;

            int spanStart;
            int spanEnd;
            if (oldCount == 0)
            {
                // Pure insertion after oldStart (oldStart == 0 inserts before line 1).
                if (oldStart < 1)
                    return $"Patch inserts before the first declaration in {currentPath}.";
                spanStart = oldStart;
                spanEnd = oldStart;
            }
            else
            {
                spanStart = oldStart;
                spanEnd = oldStart + oldCount - 1;
            }

            var enclosing = allowed.FirstOrDefault(d =>
                string.Equals(d.Path, currentPath, StringComparison.Ordinal) &&
                spanStart >= d.StartLine &&
                spanEnd <= d.EndLine);

            if (enclosing is null)
            {
                var touchesAny = allowed.Any(d =>
                    string.Equals(d.Path, currentPath, StringComparison.Ordinal) &&
                    spanStart <= d.EndLine && spanEnd >= d.StartLine);
                return touchesAny
                    ? $"Patch hunk crosses declaration boundary at {currentPath}:{spanStart}-{spanEnd}."
                    : $"Patch hunk modifies non-target declaration or neighbor at {currentPath}:{spanStart}-{spanEnd}.";
            }
        }

        return sawHunk ? null : "Patch contains no reviewable diff hunks.";
    }
}
