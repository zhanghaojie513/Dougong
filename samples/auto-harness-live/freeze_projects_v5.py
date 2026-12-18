"""Three-file transformation contracts. Each stage and the composition are verified."""
import freeze_projects_v2
from freeze_projects import projects,freeze

transfer=projects[-2:]
del projects[2:]


def pipeline(name,names,goal,*samples):
    a,b,c=[n+'.js' for n in names.split()]
    def probes(x,y,z,w):
        return [dict(Module=a,Input=x,Expected=y),dict(Module=b,Input=y,Expected=z),
                dict(Module=c,Input=z,Expected=w),dict(Module=c,Via=[a,b],Input=x,Expected=w)]
    projects.append(dict(Id=name,Requirement=goal+" Each function implements only its named stage; the host connects them.",
                         Files={n+'.js':f'function {n}(input){{return null}}' for n in names.split()},
                         Examples=probes(*samples[0]),Tests=sum([probes(*s) for s in samples[1:]],[])))

pipeline('build-diagnostics','errors locations rollup',
         'errors keeps text lines starting with E: only. locations converts E:file:line strings to [file,integer] pairs. rollup maps each filename to its minimum line number.',
         (['E:a:3','W:b:2','E:a:1'],['E:a:3','E:a:1'],[['a',3],['a',1]],{'a':1}),
         ([],[],[],{}),(['E:b:10','E:c:4'],['E:b:10','E:c:4'],[['b',10],['c',4]],{'b':10,'c':4}))
pipeline('provider-latency','validTimes sortedTimes median',
         'validTimes filters array for nonnegative finite numbers only (no strings). sortedTimes sorts numeric ascending. median takes already sorted array, mean of middle two if even, null for empty.',
         ([30,-1,2,'9',None],[30,2],[2,30],16),([],[],[],None),([0,3,1],[0,3,1],[0,1,3],1))
pipeline('diff-metadata','headers filenames roots',
         'headers filters lines beginning with +++ b/ only. filenames strips this literal prefix. roots takes path array and returns unique first slash-separated components in first order.',
         (['--- a/foo','+++ b/src/a'],['+++ b/src/a'],['src/a'],['src']),
         ([],[],[],[]),(['+++ b/z/a','+++ b/a','+++ b/z/b'],['+++ b/z/a','+++ b/a','+++ b/z/b'],['z/a','a','z/b'],['z','a']))
pipeline('test-filter','testNames selected argumentsFor',
         'testNames maps records to their name strings. selected keeps names ending in Tests case sensitively. argumentsFor returns a single string joining names with | prefixing each name with FullyQualifiedName~, empty string if no names.',
         ([{'name':'A.Tests'},{'name':'App'}],['A.Tests','App'],['A.Tests'],'FullyQualifiedName~A.Tests'),
         ([],[],[],''),([{'name':n} for n in ['BTests','CTests','tests']],['BTests','CTests','tests'],['BTests','CTests'],'FullyQualifiedName~BTests|FullyQualifiedName~CTests'))
pipeline('commit-subjects','subjects tickets uniqueTickets',
         'subjects takes list of commit messages and keeps only first line of each, trimmed. tickets extracts first substring matching uppercase PROJ- and one or more digits per subject, omitting subjects without match. uniqueTickets deduplicates exact ticket strings preserving order.',
         ([' PROJ-1 test\nmore','hello '],['PROJ-1 test','hello'],['PROJ-1'],['PROJ-1']),
         ([],[],[],[]),(['fix PROJ-21','PROJ-21 PROJ-1','PROJ-2'],['fix PROJ-21','PROJ-21 PROJ-1','PROJ-2'],['PROJ-21','PROJ-21','PROJ-2'],['PROJ-21','PROJ-2']))
pipeline('telemetry-spans','finished elapsed slowest',
         'finished takes spans {id,start,end} keeping only numeric end >= start. elapsed converts to [id,end-start] pairs. slowest takes pairs and returns id of first maximum duration, or null for empty.',
         ([dict(id='a',start=2,end=4),dict(id='b',start=5,end=None)],[dict(id='a',start=2,end=4)],[['a',2]],'a'),
         ([dict(id='b',start=4,end=2)],[],[],None),([dict(id=n,start=0,end=0) for n in 'ab'],[dict(id=n,start=0,end=0) for n in 'ab'],[['a',0],['b',0]],'a'))
pipeline('build-flags','tokens definitions overrides',
         'tokens takes a command string and splits on whitespace omitting empty tokens. definitions keeps only tokens starting -D and removes that prefix. overrides converts definitions to object, KEY=value splits at first =, bare KEY maps to true, last wins.',
         (' cc -DDEBUG -DX=2 ',['cc','-DDEBUG','-DX=2'],['DEBUG','X=2'],{'DEBUG':True,'X':'2'}),
         ('',[],[],{}),('-DX=3 -DX=a=b',['-DX=3','-DX=a=b'],['X=3','X=a=b'],{'X':'a=b'}))
pipeline('code-coverage','totals ratios warning',
         'totals converts array of [covered,total] into one pair of column sums starting [0,0]. ratios takes a single pair, returns nearest integer percent, null for zero denominator. warning takes percent or null, returns unknown for null, low below 80, else ok (strings).',
         ([[2,3],[1,1]],[3,4],75,'low'),([],[0,0],None,'unknown'),([[4,5]],[4,5],80,'ok'),([[2,3]],[2,3],67,'low'))
pipeline('directory-map','directories frequencies hotspots',
         'directories takes slash-separated file paths and returns their parent paths, using dot for no slash. frequencies returns map of string to count. hotspots takes count object and returns sorted keys with count >= 2.',
         (['src/a','src/b','x'],['src','src','.'],{'src':2,'.':1},['src']),([],[],{},[]),
         (['z/k/a','b','c','z/k/d'],['z/k','.','.','z/k'],{'z/k':2,'.':2},['.','z/k']))
pipeline('red-builds','statuses runs longest',
         'statuses maps job records to status strings. runs maps a list of statuses to lengths of maximal consecutive failed streaks in order (omit zero lengths). longest takes streak lengths and returns maximum or zero.',
         ([dict(status=s) for s in ['failed','passed','failed','failed']],['failed','passed','failed','failed'],[1,2],2),
         ([],[],[],0),([dict(status='skipped'),dict(status='failed')],['skipped','failed'],[1],1))
projects.extend(transfer)
if __name__=="__main__":
    freeze()
