namespace Dougong.Evolution;

/// <summary>Trusted, host-measured line coverage of a single test on a pinned checkout.</summary>
public sealed record RepositoryTestTrace(string Id,bool Passed,Dictionary<string,int[]> Lines);

/// <summary>Optional spectrum localization. Only declarations in the existing production
/// index are eligible. The manifest binds these observations to the same base revision.</summary>
public sealed record RepositoryCoverage(string BaseCommit,RepositoryTestTrace[] Tests)
{
    internal void Validate(string commit)
    {
        SdkPatchRules.Commit(BaseCommit);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        if(BaseCommit!=commit || Tests is not {Length:>=2 and <=256} ||
           !Tests.Any(t=>t is {Passed:true}) || !Tests.Any(t=>t is {Passed:false}))
            throw new InvalidDataException("Missing controls or stale coverage.");
        var count=0;
        foreach(var t in Tests)
        {
            if(t==null || string.IsNullOrWhiteSpace(t.Id) || !ids.Add(t.Id) || t.Lines is not {Count:>=1 and <=512})
                throw new InvalidDataException("Invalid test coverage.");
            foreach(var (path,lines) in t.Lines)
            {
                SdkPatchRules.Path(path);
                if(lines is not {Length:>0} || (count+=lines.Length)>200000 ||
                   lines.Any(line=>line<=0) || lines.Distinct().Count()!=lines.Length)
                    throw new InvalidDataException("Invalid covered line.");
            }
        }
    }

    internal RepositorySymptoms.Hit[] Rank(RepositoryDeclarationIndex corpus)
    {
        Validate(BaseCommit);
        var failures=Tests.Count(t=>!t.Passed);
        var spectrum=new Dictionary<(string,int),(int Fail,int Pass)>();
        foreach(var test in Tests)
            foreach(var (path,lines) in test.Lines)
                foreach(var line in lines)
                {
                    var key=(path,line);
                    var (f,p)=spectrum.GetValueOrDefault(key);
                    spectrum[key]=test.Passed?(f,p+1):(f+1,p);
                }
        var hits=new List<(RepositorySymptoms.Hit Hit,double Mean)>();
        foreach(var doc in corpus.Documents)
        {
            var site=doc.Site;
            double max=0,total=0;
            var count=0;
            for(var line=site.Line;line<=doc.EndLine;line++)
            {
                var (f,p)=spectrum.GetValueOrDefault((site.Path,line));
                if(f==0)continue;
                var score=f/Math.Sqrt(failures*(double)(f+p));
                total+=score;
                max=Math.Max(max,score);
                count++;
            }
            if(count>0)hits.Add((new(site,0,0,0,0,count){Spectrum=max},total/count));
        }
        return hits.OrderByDescending(x=>x.Hit.Score).ThenByDescending(x=>x.Mean)
            .ThenByDescending(x=>x.Hit.Coverage).ThenBy(x=>x.Hit.Site.Path,StringComparer.Ordinal)
            .ThenBy(x=>x.Hit.Site.Line).Select(x=>x.Hit).ToArray();
    }
}
