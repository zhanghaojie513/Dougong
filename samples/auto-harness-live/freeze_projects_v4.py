"""Independent, explicitly composed modules. V2's unseen domains remain unchanged."""
import freeze_projects_v2
from freeze_projects import projects,freeze

transfer=projects[-2:]
del projects[2:]


def pair(name,left,right,goal,samples):
    a,b=left+'.js',right+'.js'
    def probes(row):
        x,y,z=row
        return [dict(Module=a,Input=x,Expected=y),dict(Module=b,Input=y,Expected=z),
                dict(Module=b,Via=[a],Input=x,Expected=z)]
    projects.append(dict(Id=name,Requirement=goal,
                         Files={n+'.js':'function '+n+'(input){return input}' for n in (left,right)},
                         Examples=probes(samples[0]),Tests=sum([probes(s) for s in samples[1:]],[])))


pair("release-table","released","catalogue",
     "released filters out records where draft is true; catalogue accepts released records and returns sorted unique package names (name field).",
     [([dict(name='c',draft=True),dict(name='b',draft=False)],[dict(name='b',draft=False)],['b']),
      ([],[],[]),([dict(name=x) for x in 'zaz'],[dict(name=x) for x in 'zaz'],['a','z'])])
pair("path-breadcrumb","segments","crumbs",
     "segments splits slash-delimited paths removing empty components and literal dot segments only. crumbs accepts segments, returns every cumulative slash-joined prefix without leading slash.",
     [('/src//a/./b',['src','a','b'],['src','src/a','src/a/b']),('/',[],[]),('.git/y/',['.git','y'],['.git','.git/y'])])
pair("test-results","failedCases","suiteCounts",
     "failedCases keeps rows with status equal to failed, preserves order. suiteCounts takes failure rows and returns counts per suite as a JSON object.",
     [([dict(suite='s',status=x) for x in ['passed','failed']],[dict(suite='s',status='failed')],{'s':1}),
      ([dict(suite='a',status='skipped')],[],{}),([dict(suite=x,status='failed') for x in 'abb'],[dict(suite=x,status='failed') for x in 'abb'],{'a':1,'b':2})])
pair("text-preview","paragraphs","preview",
     "paragraphs splits LF text on blank lines (two or more consecutive LF), trims blocks, removes empty blocks. preview takes an array of paragraphs; return the first two joined by a single LF, append … only when more than two.",
     [(' one\n\ntwo\n\nthree',['one','two','three'],'one\ntwo…'),('   ',[],''),('a\nb\n\n\n c ',['a\nb','c'],'a\nb\nc')])
pair("duration-chart","millis","bands",
     "millis converts array of nonnegative seconds to integer milliseconds rounded to nearest. bands accepts array of milliseconds and returns three counts [under 100,100 to 999 inclusive,1000 or more].",
     [([0.002,0.12,1.2],[2,120,1200],[1,1,1]),([],[],[0,0,0]),([0,0.0996,0.999,1],[0,100,999,1000],[1,2,1])])
pair("byte-stream","hexBytes","checksum",
     "hexBytes decodes an even-length hexadecimal string into an array of unsigned byte numbers. checksum accepts byte array, returns sum modulo 256 as uppercase two-digit hex string padded with 0.",
     [('0aFF',[10,255],'09'),('',[],'00'),('F0A00b',[240,160,11],'9B')])
pair("event-log","messages","tails",
     "messages takes array of events, keeps text values of assistant role only, including empty strings. tails takes string array, returns last three strings newest first without deduplication.",
     [([dict(role='user',text='q'),dict(role='assistant',text='a')],['a'],['a']),([],[],[]),
      ([dict(role='assistant',text=x) for x in ['a','b','b','']],['a','b','b',''],['','b','b'])])
pair("progress-series","cumulative","highwater",
     "cumulative converts a numeric array of deltas to running sums. highwater takes running sums and returns the first zero-based index of the maximum value, or -1 for empty input.",
     [([3,-1,5],[3,2,7],2),([],[],-1),([-2,-2,2],[-2,-4,-2],0)])
pair("config-layer","assignments","settings",
     "assignments takes array of lines, skips lines without =, splits each remaining on first =, trims both parts, returns [key,value] pairs. settings takes pairs and returns a JSON object with last assignment per key, keeping empty strings.",
     [([' a= x ','skip','a=y'],[['a','x'],['a','y']],{'a':'y'}),([],[],{}),(['x=a=b','z='],[['x','a=b'],['z','']],{'x':'a=b','z':''})])
pair("artifact-manifest","suffixes","frequent",
     "suffixes takes array of filenames. Take text after final dot lowercase, skip files without dot or empty suffix, preserve duplicates. frequent takes array of suffixes and returns most frequent suffix, tie lexically smallest, null if empty.",
     [(['a.cs','b.CS','README','t.py'],['cs','cs','py'],'cs'),(['x.'],[],None),(['a.tar.GZ','b.a'],['gz','a'],'a')])
projects.extend(transfer)
if __name__=='__main__':
    freeze()
