using System.Text.RegularExpressions;

namespace Dougong.Evolution;

/// <summary>Rank witnessed repairs by issue vocabulary and overlap with executable source.</summary>
internal static class RepositoryLessonSearch
{
    private static readonly HashSet<string> Noise = new(
        "and the for not with that this when from keep should must return returns function preserve python javascript object value input invalid raise throw else true false var let const def".Split(' '));

    private static HashSet<string> Terms(string text) =>
        Regex.Matches(Regex.Replace(text, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant(), "[a-z]{3,}")
            .Select(m => m.Value.Length > 4 && m.Value.EndsWith('s') ? m.Value[..^1] : m.Value)
            .Where(w => !Noise.Contains(w)).ToHashSet(StringComparer.Ordinal);

    // A topical match can belong to the same subsystem yet fix a different defect.
    // Only advise if the problem independently describes a majority of the lesson
    // and the faulty code shares evidence with the removed side of its patch.
    internal static IEnumerable<RepositoryLesson> Grounded(string issue,IEnumerable<string> source,RepositoryLesson[] history)
    {
        var query=Terms(issue);
        var lines=source.ToArray();
        var witnessed=history.Where(h=>h.Before.Any(x=>x) && h.Before.Any(x=>!x) &&
            h.Before.Length==h.After.Length && h.After.All(x=>x)).ToArray();
        var ranked=Rank(issue,lines,witnessed).ToArray();
        static string Shape(string l)=>Regex.Replace(l.Trim(),@"'[^'\r\n]*'|""[^""\r\n]*""","<literal>");
        var statements=lines.Select(Shape).Where(l=>l.Length!=0).ToLookup(l=>l,StringComparer.Ordinal);
        // A repeated statement can occur under incompatible guards. Do not allow a
        // single precedent to prescribe the same change across distinct branches.
        foreach(var lesson in ranked.Concat(witnessed.Except(ranked)))
        {
            var topic=Terms(lesson.Summary);
            if(topic.Count<2 || topic.Intersect(query).Count()*2<=topic.Count)continue;
            var anchors=lesson.Change.Split('\n')
                .Where(l=>l.StartsWith('-') && !l.StartsWith("---"))
                .Select(l=>Shape(l[1..]))
                .Where(l=>Terms(l).Count>0 && statements.Contains(l)).Distinct().ToArray();
            if(anchors.Length!=1 || statements[anchors[0]].Count()!=1)continue;
            if(!ranked.Contains(lesson) && (anchors[0].Length<16 || !topic.IsSubsetOf(query)))continue;
            yield return lesson;
        }
    }

    private static IEnumerable<string> Fragments(string code)
    {
        var tokens=Regex.Matches(code,@"[a-zA-Z_]\w*|\d+|[^\s]").Select(m=>m.Value).ToArray();
        for(var i=0;i+5<=tokens.Length;i++)
        {
            var group=tokens[i..(i+5)];
            if(group.Count(t=>t.Length>=3)>=2 && group.Any(t=>t.Length==1 && !char.IsLetterOrDigit(t[0])))
                yield return string.Join(" ",group);
        }
    }

    // Cross-function examples require the same source module, independent
    // symptom agreement and one small, witnessed change. No edit is inferred.
    internal static (RepositoryLesson Lesson,string Delta)? Analogy(string issue,string path,RepositoryLesson[] history,string[] source)
    {
        var query=Terms(issue);
        var choices=new List<(RepositoryLesson Lesson,string Delta)>();
        foreach(var lesson in history)
        {
            var topic=Terms(lesson.Summary);
            if(topic.Count<2 || topic.Intersect(query).Count()<2 ||
               topic.Intersect(query).Count()*3<topic.Count*2 ||
               lesson.Before.Length!=lesson.After.Length || !lesson.Before.Any(x=>x) ||
               !lesson.Before.Any(x=>!x) || !lesson.After.All(x=>x))continue;
            var records=lesson.Change.Split('\n');
            if(records.Count(s=>s.StartsWith("+++ "))!=1 ||
               !records.Any(s=>s.StartsWith("+++ b/") && path.EndsWith("/"+s[6..],StringComparison.Ordinal)))continue;
            var hunks=Regex.Split(lesson.Change,@"(?m)^@@ ").Skip(1).ToArray();
            if(hunks.Length==0)continue;
            if(hunks.Length>1)
            {
                // Multi-hunk changes can cover unrelated functions. Select a
                // unique hunk by an unchanged nontrivial fragment of faulty code.
                var fragments=source.SelectMany(Fragments).ToLookup(t=>t);
                var matched=hunks.Where(h=>h.Split('\n').Where(l=>l.StartsWith('-'))
                    .SelectMany(Fragments).Any(f=>fragments[f].Count()==1)).Take(2).ToArray();
                if(matched.Length!=1)continue;
                records=matched[0].Split('\n');
            }
            var delta=records.Where(s=>s.Length>1 && s[0] is '+' or '-' && !s.StartsWith("+++") && !s.StartsWith("---"))
                .Where(s=>s[1..].Trim() is {Length:>0} t && !t.StartsWith('#') && !t.StartsWith("//")).ToArray();
            if(delta.Length is 0 or >6 || !delta.Any(l=>l[0]=='+') || delta.Sum(l=>l.Length)>320)continue;
            choices.Add((lesson,string.Join("\n",delta)));
        }
        if(choices.Count==0)return null;
        if(choices.Count==1)return choices[0];

        // A longer insertion may extend the same guard with another boundary.
        // Require the entire shorter edit, including indentation, and independent
        // support for the more specific summary. Equal or conflicting edits abstain.
        choices.Sort((a,b)=>b.Delta.Length.CompareTo(a.Delta.Length));
        var complete=choices[0];
        var symptoms=Terms(complete.Lesson.Summary);
        if(!symptoms.IsSubsetOf(query) || complete.Delta.Split('\n').Any(l=>l[0]!='+'))return null;
        foreach(var other in choices.Skip(1))
        {
            if(!complete.Delta.StartsWith(other.Delta+"\n",StringComparison.Ordinal) ||
               !Terms(other.Lesson.Summary).IsProperSubsetOf(symptoms))return null;
        }
        return complete;
    }

    // Cross-module advice must be witnessed by an actual change. Never expose
    // the historical identifiers, literals or replacement text to the editor.
    internal static (RepositoryLesson Lesson,string Advice)? Principle(
        string issue,string[] source,RepositoryLesson[] history)
    {
        var code=string.Join("\n",source);
        bool Report(string pattern)=>Regex.IsMatch(issue,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        bool Has(string pattern)=>Regex.IsMatch(code,pattern);
        var matches=new List<(RepositoryLesson,string)>();
        foreach(var h in history)
        {
            if(h.Before.Length!=h.After.Length || !h.Before.Any(b=>b) || !h.Before.Any(b=>!b) || !h.After.All(b=>b))continue;
            var lines=h.Change.Split('\n');
            if(lines.Count(l=>l.StartsWith("+++ "))!=1)continue;
            bool Change(string pattern)=>Regex.IsMatch(h.Change,pattern,RegexOptions.Multiline);
            // Transfer a witnessed invariant only when both the symptom and
            // executable operations agree. No historical code enters the prompt.
            if(Report(@"\bempty (?:iterable|sequence|iterator|input|collection|list)s?\b") &&
               Report(@"\b(?:no (?:elements|items|output)|produce nothing|yield nothing|empty result)\b") &&
               Has(@"(?m)^ +(?:\w+ = )?next\(\w+\)") && !Has(@"except StopIteration\b") &&
               Change(@"^- +yield (\w+)\n\+ +if \1:\n\+ +yield \1$"))
                matches.Add((h,"An empty input should produce no elements. Check the first iterator advance for exhaustion without consuming an extra element. Preserve the iterator contract and explicit initial values."));
            if(Report(@"\b(?:null|nullish|undefined|missing)\b") &&
               Report(@"\b(?:objects?|collections?|properties|property|lookup|access|read|index|array)\b") &&
               Has(@"\b\w+\s*\[\s*(?:0|\w+)\s*\]|\b\w+\.length\b") &&
               Change(@"^\+ +(\w+) = \1 \|\| \{\};$"))
                matches.Add((h,"Check the receiver before reading properties or indexes. Follow the current null contract and preserve non-null values."));
            if(Report(@"\bnegative\b") && Report(@"\b(?:index|indices|positions?|offsets?|bounds?)\b") &&
               Has(@"\.(?:slice|splice|substring)\(|\b\w+\[\w+\]|\+= len\(self\)") &&
               Change(@"^\+ +var \w+ = (\w+) < 0 \? \w+\.length \+ \1 : \1;"))
                matches.Add((h,"Normalize negative positions against the original length before mutation. Check both endpoints and out-of-range values."));
            if(Report(@"\b(?:iterators?|generators?|one.pass|single.use)\b") &&
               Report(@"\b(?:exhaust\w*|repeated\w*|repeat|twice|consum\w*)\b") &&
               Has(@"\b(?:iter|next|list|tuple|product|zip)\(|\bfor +\w+ +in\b") &&
               Change(@"^\+ +\w+ = tuple\(map\(tuple, .*\)\) \* repeat$"))
                matches.Add((h,"A one-shot iterator cannot be traversed twice. Preserve the consumed items needed by later passes and respect the required laziness."));
            if(Report(@"\b(?:size|width|length|chunks?|step)\b") &&
               Report(@"\bnegative\b") && Report(@"\bValueError\b") &&
               Has(@"\b(?:range|islice|count)\(|\[[^\]]*:[^\]]*\]") &&
               Change(@"^\+ +if \w+ < 0:\n\+ +raise ValueError\(") &&
               Report(@"\bzero\b")==Change(@"^\+ +if \w+ == 0:$"))
                matches.Add((h,"Validate the size before slicing or advancing the iterator. Check negative and zero values separately against the requested behavior."));
            if(Report(@"\b(?:optional|omitted|missing|default)\b") &&
               Report(@"\b(?:bounds?|limits?|lower|upper|parameter|argument)\b") &&
               Regex.Matches(code,@"\b(\w+)\s*=\s*None\b").Any(m=>
                   Has(@"\b"+Regex.Escape(m.Groups[1].Value)+@"\s*(?:<|>)") &&
                   !Has(@"\b"+Regex.Escape(m.Groups[1].Value)+@"\s+is (?:not )?None\b")) &&
               Change(@"^\+ +.* if (\w+) is None else \1$"))
                matches.Add((h,"Resolve each omitted argument before comparing values. Do not confuse an explicit zero or false value with omission."));
            // Reuse the precondition, not the old return type. A bare index
            // into an unrelated local variable is not evidence for this rule.
            if(Report(@"\bempty (?:strings?|sequences?|collections?|tuples?)\b") &&
               !Report(@"\b(?:reject|throw|raise|never|nonempty|non-empty)\b|\[\]") &&
               Change(@"^\+ +if not (\w+):\n\+ +return \[\]$") &&
               Regex.Matches(code,@"(?m)^def \w+\((\w+)\b") is [var parameter])
            {
                var arg=Regex.Escape(parameter.Groups[1].Value);
                if(Has(@"\b"+arg+@"\[\s*(?:0|-1)\s*\]") &&
                   !Has(@"\bif\s+(?:not\s+)?"+arg+@"\s*:|\bif\s+len\("+arg+@"\)\s*==\s*0\s*:"))
                    matches.Add((h,"Guard the first or last index against empty input. Derive the empty result from the current contract. Check singleton and nonempty cases independently."));
            }
            if(Report(@"\bempty\b") && Report(@"\[\]|empty (?:list|array|collection|sequence) (?:result|output)|return (?:an )?empty (?:list|array)") &&
               !Report(@"\b(?:raise|reject|throw|nonempty|non-empty)\b") &&
               Has(@"\w+\[0\]|\b(?:max|min|next)\(") &&
               Change(@"^\+ +if not \w+:\n\+ +return \[\]$"))
                matches.Add((h,"Check empty input before the first index, extremum or iterator read. Preserve the required empty collection result and test a singleton separately."));
            if(Report(@"\b(?:throw|throws|raise)\s+(?:a\s+)?TypeError\b") &&
               !Report(@"\b(?:return|returns) (?:a |an )?TypeError|\b(?:never|not) throw") &&
               Has(@"\b(?:typeof|Array\.isArray|Number\.is\w+|return new TypeError)\b") &&
               Change(@"^- +return new TypeError\(.*\n\+ +throw new TypeError\("))
                matches.Add((h,"Check how invalid arguments leave the function. Returning an error object does not throw it. Validate before converting the input and preserve valid results."));
            if(Report(@"\b(?:zero|falsey|falsy|false)\b") && Report(@"\b(?:callable|key|argument|parameter)\b") &&
               Regex.Matches(code,@"\b(\w+)\s*=\s*None\b").Any(m=>
                   Has(@"\bif +"+Regex.Escape(m.Groups[1].Value)+@" +and +(?:not +)?callable\("+Regex.Escape(m.Groups[1].Value)+@"\)")) &&
               Change(@"^- +.*= (\w+) or ") && Change(@"^\+ +.* if (\w+) is None else \1$"))
                matches.Add((h,"A falsey selector may still be explicitly supplied. Distinguish omission from zero before deciding whether a selector is callable."));
            if(Report(@"\b(?:falsey|falsy|zero|false)\b") && Report(@"\b(?:missing|absent|omitted|optional|None)\b") &&
               Has(@"\b\w+\s*=\s*None\b") && Has(@"\b(?:if|elif|and|or) +\w+\s*(?:or\b|:)") &&
               Change(@"^- +.*= (\w+) or ") && Change(@"^\+ +.* if (\w+) is None else \1$"))
                matches.Add((h,"Distinguish omission from a supplied falsey argument. Check each optional value independently and test both omitted and explicit falsey values."));
            if(Report(@"\b(?:type|integer|noninteger|nonintegers)\b") &&
               Report(@"\b(?:compare|comparing|negative|numeric|constraints|before)\b") &&
               Has(@"\bif +\w+ *< *0:") &&
               Change(@"^- +if (\w+) < 0:") && Change(@"^\+ +if not isinstance\((\w+), int\) or \1 < 0:"))
                matches.Add((h,"Check type before ordering a value against a numeric bound. Compare invalid types and out-of-range numbers separately using the current exception contract."));
            if(Report(@"\b(?:delimiter|separator)\b") && Report(@"\bempty (?:fields|strings|tokens|elements)\b") &&
               Has(@"\.(?:strip|rstrip|lstrip|trim)\(") &&
               Change(@"^- +if \w+ == (\w+):") && Change(@"^\+ +\w+ \+= \w+_length$") &&
               Change(@"^\+ {1,4}\w+\.append\(\w+\[\w+:\]\)$"))
                matches.Add((h,"Track separator positions independently of content. Empty fields still count. Check leading, trailing and adjacent separators without stripping data characters."));
        }
        return matches.Count==1?matches[0]:null;
    }

    // A repair already present in one branch is an example, not an edit.
    // Require a unique verbatim addition plus independent symptom agreement.
    internal static (RepositoryLesson Lesson,int Line)? Example(string issue,string[] source,RepositoryLesson[] history)
    {
        var query=Terms(issue);
        var positions=source.Select((line,i)=>(line:line.Trim(),id:i+1))
            .ToLookup(r=>r.line,r=>r.id,StringComparer.Ordinal);
        var candidates=new List<(RepositoryLesson Lesson,int Line)>();
        foreach(var lesson in history)
        {
            var topic=Terms(lesson.Summary);
            if(topic.Count<3 || !topic.IsSubsetOf(query) ||
               lesson.Before.Length!=lesson.After.Length || !lesson.Before.Any(x=>x) ||
               !lesson.Before.Any(x=>!x) || !lesson.After.All(x=>x))continue;
            var lines=lesson.Change.Split('\n');
            if(lines.Any(l=>l.StartsWith('-') && !l.StartsWith("---") &&
                l.Trim().Length>12 && positions.Contains(l[1..].Trim())))continue;
            var found=lines.Where(l=>l.StartsWith('+') && !l.StartsWith("+++"))
                .Select(l=>l[1..].Trim())
                .Where(l=>l.Length>=24 && Terms(l).Count>=3 &&
                    !l.StartsWith("//") && !l.StartsWith('#') && !l.StartsWith(">>>"))
                .SelectMany(l=>positions[l]).Distinct().Take(2).ToArray();
            if(found.Length==1)candidates.Add((lesson,found[0]));
        }
        return candidates.Count==1 ? candidates[0] : null;
    }

    internal static IEnumerable<RepositoryLesson> Rank(string issue, IEnumerable<string> source, RepositoryLesson[] history)
    {
        var query = Terms(issue);
        var code = Terms(string.Join("\n", source));
        var candidates = history.Select(h =>
        {
            var topic = Terms(h.Summary);
            var delta = Terms(string.Join("\n", h.Change.Split('\n').Where(l =>
                (l.StartsWith('+') || l.StartsWith('-')) && !l.StartsWith("+++") && !l.StartsWith("---"))));
            var common = topic.Intersect(query).Count();
            var shape = delta.Intersect(code).Count();
            // A shared API plus identical surrounding code does not identify the bug.
            // Require independent issue vocabulary, including a term not already
            // explained by the source, before proposing a historical transplant.
            var symptom = topic.Intersect(query).Except(code).Any();
            var additions=Terms(string.Join("\n",h.Change.Split('\n').Where(l=>l.StartsWith('+')&&!l.StartsWith("+++"))));
            var introduced=additions.Intersect(topic).Except(code).ToArray();
            var aligned=introduced.Length==0 || introduced.Any(query.Contains);
            var score = common >= 2 && symptom && aligned
                ? 4 * common + Math.Min(4, shape) : 0;
            return (lesson:h, score);
        });
        return candidates.Where(x => x.score > 0).OrderByDescending(x => x.score)
            .ThenBy(x => x.lesson.Commit, StringComparer.Ordinal).Select(x => x.lesson).Take(2);
    }
}
