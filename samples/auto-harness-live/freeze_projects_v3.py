"""Fresh SDK development tasks; retain the untouched validation and transfer partitions."""
import freeze_projects_v2
from freeze_projects import add, projects, freeze

transfer=projects[-2:]
del projects[2:]


def task(name,goal,left,right,left_public,right_public,unit,combined):
    add(name,goal,*[f"function {n}(input){{return {body}}}" for n,body in [left,right]],
        [right_public],unit,combined)
    x,y=left_public
    projects[-1]['Examples'].insert(0,dict(Module=left[0]+'.js',Input=x,Expected=y))


task("goal-policy",
     "Fix goal loop policy. remaining takes {limit,started} and returns nonnegative rounds left. decide takes same plus done,blocked booleans. Return first applicable: 'done' when done; 'limit' when no rounds remain; 'blocked' when blocked and started >= 3; otherwise 'continue'.",
     ('remaining','input.limit-input.started'),('decide',"input.blocked?'blocked':'continue'"),
     (dict(limit=8,started=3),5),(dict(limit=8,started=1,blocked=True,done=False),'continue'),
     [(dict(limit=2,started=4),0),(dict(limit=3,started=3),0)],
     [(dict(limit=3,started=3,done=True,blocked=False),'done'),(dict(limit=4,started=3,blocked=True,done=False),'blocked'),(dict(limit=3,started=3,blocked=True,done=False),'limit')])
task("title-fallback",
     "Implement session titles. squash takes a string, trims and collapses consecutive whitespace to one space. title takes array of strings, uses first nonempty squashed entry, or （无标题）. Cap at 20 Unicode code points including final … if truncated.",
     ('squash','input.trim()'),('title','input[0]'),
     (' a  b ','a b'),(['','hello  team'],'hello team'),
     [(' a\t\nb ','a b'),(' ','')],[([], '（无标题）'),(['x'*20],'x'*20),(['😀'*21],'😀'*19+'…')])
task("deadline-report",
     "Fix tool timeout reporting. duration takes integer milliseconds, format below 1000 as N 毫秒, else decimal seconds without trailing fractional zeros followed by space 秒. report takes {limit,elapsed,cancelled}; first applicable: cancelled -> 'cancelled', elapsed >= limit -> 'timeout ' plus duration(limit), else 'ok'.",
     ('duration',"input+' 秒'"),('report',"'ok'"),
     (1250,'1.25 秒'),(dict(limit=500,elapsed=502,cancelled=False),'timeout 500 毫秒'),
     [(0,'0 毫秒'),(1000,'1 秒'),(1001,'1.001 秒')],
     [(dict(limit=2,elapsed=2,cancelled=True),'cancelled'),(dict(limit=2000,elapsed=2000,cancelled=False),'timeout 2 秒'),(dict(limit=1,elapsed=0,cancelled=False),'ok')])
task("version-selection",
     "Repair release selection. parseTag accepts exactly vMAJOR.MINOR.PATCH with three decimal integer components, no leading zeros except zero. Return numeric array or null. newest takes tag strings and returns greatest valid tag by numeric tuple, null if none.",
     ('parseTag',"input.slice(1).split('.')"),('newest','input.sort().pop()'),
     ('v1.2.3',[1,2,3]),(['v1.2.3','v1.10.0'],'v1.10.0'),
     [('v0.0.1',[0,0,1]),('v01.2.0',None),('v1.0.0-beta',None)],
     [([],None),(['bad','v2.0.0','v1.99.0'],'v2.0.0'),(['v1.0.11','v1.0.9'],'v1.0.11')])
task("pipeline-status",
     "Implement job summary. state takes array of statuses; choose first present in priority failed,running,pending,success, else skipped. summarize receives records {job,status}. Group by job and return sorted [job,state] pairs by job name.",
     ('state','input[0]'),('summarize','input.map(x=>x.job)'),
     (['success','running'],'running'),([dict(job='z',status='failed')],[['z','failed']]),
     [([],'skipped'),(['pending','failed'],'failed'),(['skipped','success'],'success')],
     [([],[]),([dict(job=n,status=s) for n,s in [('z','success'),('a','pending'),('z','running')]],[['a','pending'],['z','running']])])
task("plugin-discovery",
     "Fix plugin precedence. enabled takes array of {id,disabled} records, filters disabled:true. discover takes {local,global} plugin arrays, scans enabled local then enabled global records, keeps first occurrence per case-insensitive id, return array of original id strings in encounter order.",
     ('enabled','input.filter(x=>x.disabled)'),('discover','input.global'),
     ([dict(id='x',disabled=True)],[]),(dict(local=[dict(id='Ab')],**{'global':[dict(id='ab')]}),['Ab']),
     [([dict(id='u')],[dict(id='u')]),([],[])],
     [({'local':[dict(id='b',disabled=True)],'global':[dict(id='B')]},['B']),({'local':[dict(id='y'),dict(id='Y')],'global':[dict(id='x')]},['y','x'])])
task("message-redelivery",
     "Implement ordered IPC delivery. bySequence takes {expected,events} with events {n,text}, keeps first per n where n>=expected and returns records sorted numerically. deliver takes same input and returns {next,text} by concatenating only contiguous events beginning at expected, next is first missing n.",
     ('bySequence','input.events'),('deliver','input.text'),
     (dict(expected=2,events=[dict(n=1,text='a')]),[]),(dict(expected=1,events=[dict(n=1,text='X'),dict(n=3,text='Z')]),dict(next=2,text='X')),
     [(dict(expected=2,events=[dict(n=n,text=t) for n,t in [(10,'a'),(2,'b'),(2,'c')]]),[dict(n=2,text='b'),dict(n=10,text='a')])],
     [(dict(expected=4,events=[]),dict(next=4,text='')),(dict(expected=0,events=[dict(n=n,text=t) for n,t in [(1,'b'),(0,'a'),(0,'X')]]),dict(next=2,text='ab'))])
task("line-endings",
     "Implement formatting preservation for an editor. ending takes text and returns first encountered newline sequence (CRLF, LF or CR) default LF. spliceLine takes {text,line,value} one-based, replace that line's content retaining every original separator, return null for invalid line number. Trailing separator does not add another line.",
     ('ending',"'\\n'"),('spliceLine','input.value'),
     ('a\r\nb','\r\n'),(dict(text='a\nb\n',line=1,value='X'),'X\nb\n'),
     [('abc','\n'),('a\rb\nc','\r')],[(dict(text='a\r\nb\nc',line=2,value='z'),'a\r\nz\nc'),(dict(text='a\n',line=2,value='z'),None),(dict(text='abc',line=0,value='A'),None)])
task("token-aggregation",
     "Implement streaming telemetry. latest takes a list of cumulative nonnegative integer counters or nulls, returns last non-null value (including zero), or null. usage takes array of {request,count} events; group per request, sum latest counts, return null if any request lacks count. Zero for empty events.",
     ('latest','input.pop()'),('usage','input.length'),
     ([4,None],4),([dict(request='r',count=1),dict(request='r',count=3)],3),
     [([5,0,None],0),([],None)],
     [([],0),([dict(request='q',count=None)],None),([dict(request=k,count=v) for k,v in [('x',1),('a',4),('x',3),('a',None)]],7)])
task("branch-recovery",
     "Repair interrupted conversation recovery. closed takes an array of {kind,id} events and returns unique ids of finish or cancel in encounter order. pending takes same events and returns unique start ids with no matching closure anywhere, in start order. Ignore other kinds.",
     ('closed','input.map(x=>x.id)'),('pending','[]'),
     ([dict(kind='cancel',id='a')],['a']),([dict(kind='start',id='s')],['s']),
     [([dict(kind=k,id='x') for k in ['start','finish','cancel']],['x']),([],[])],
     [([dict(kind=k,id=v) for k,v in [('start','a'),('start','b'),('start','a'),('cancel','b'),('log','c')]],['a']),([],[])])
projects.extend(transfer)
freeze()
