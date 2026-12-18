"""Fresh, disjoint three-module engineering projects for the evidence compiler."""
from freeze_projects_v5 import pipeline,transfer,freeze,projects
del projects[2:]

pipeline("issue-triage","openIssues severityOrder issueIds",
         "openIssues filters for status equal to open. severityOrder sorts issue objects by priority number ascending then numeric id ascending. issueIds maps issues to ids.",
         ([dict(status='closed',priority=0,id=1),dict(status='open',priority=2,id=3)],[dict(status='open',priority=2,id=3)],[dict(status='open',priority=2,id=3)],[3]),
         ([],[],[],[]),([dict(status='open',priority=n,id=i) for n,i in [(3,2),(1,5),(1,4)]], [dict(status='open',priority=n,id=i) for n,i in [(3,2),(1,5),(1,4)]],[dict(status='open',priority=n,id=i) for n,i in [(1,4),(1,5),(3,2)]],[4,5,2]))
pipeline("resource-sampling","samples peaks overBudget",
         "samples keeps records with numeric cpu field. peaks returns an object mapping worker to maximum cpu. overBudget returns sorted worker names with peak > 80.",
         ([dict(worker='a',cpu=85),dict(worker='b',cpu=None)],[dict(worker='a',cpu=85)],{'a':85},['a']),
         ([],[],{},[]),([dict(worker=w,cpu=c) for w,c in [('z',90),('a',80),('z',3)]],[dict(worker=w,cpu=c) for w,c in [('z',90),('a',80),('z',3)]],{'z':90,'a':80},['z']))
pipeline("package-list","references packageIds packageLine",
         "references takes newline text and returns trimmed nonempty lines that do not start with # after trimming. packageIds takes lines name@version and strips the suffix from last @ retaining leading scope. packageLine returns sorted distinct ids joined with comma and space.",
         (' #skip\n x@1\n@y/a@2 ',['x@1','@y/a@2'],['x','@y/a'],'@y/a, x'),
         ('',[],[],''),('q@2\na@1\nq@1',['q@2','a@1','q@1'],['q','a','q'],'a, q'))
pipeline("job-queue","eligibleJobs buckets queueOrder",
         "eligibleJobs filters jobs where paused is not true. buckets returns object mapping queue name to array of job id strings in encounter order. queueOrder returns queue names sorted by descending number of jobs, ties lexically ascending.",
         ([dict(id='p',queue='q',paused=True),dict(id='a',queue='r')],[dict(id='a',queue='r')],{'r':['a']},['r']),
         ([],[],{},[]),([dict(id=i,queue=q) for i,q in zip('abcd','zyxz')],[dict(id=i,queue=q) for i,q in zip('abcd','zyxz')],{'z':['a','d'],'y':['b'],'x':['c']},['z','x','y']))
pipeline("log-folding","clean compress render",
         "clean trims each log string, removing blank ones. compress run-length groups consecutive identical lines into [string,count] pairs. render formats pairs as newline-joined text: when count > 1 append a space then (xN), otherwise the string alone.",
         ([' a ','a','  ','b'],['a','a','b'],[['a',2],['b',1]],'a (x2)\nb'),
         ([],[],[],''),(['z','x','z'],['z','x','z'],[['z',1],['x',1],['z',1]],'z\nx\nz'))
pipeline("task-groups","leaves groupName stats",
         "leaves keeps rows with empty children array. groupName maps each row to its id prefix before first colon or entire id if no colon. stats returns sorted distinct [prefix,count] rows ordered lexically by prefix.",
         ([dict(id='a:x',children=[]),dict(id='b',children=['c'])],[dict(id='a:x',children=[])],['a'],[['a',1]]),
         ([],[],[],[]),([dict(id=i,children=[]) for i in ['z','a:y','z:a:b']],[dict(id=i,children=[]) for i in ['z','a:y','z:a:b']],['z','a','z'],[['a',1],['z',2]]))
pipeline("history-export","commands dedupe numbered",
         "commands takes string lines, keeps those starting with $ followed by space, strips the two-character prefix. dedupe keeps the LAST instance of each command in order of last occurrence. numbered adds 1-based numbering as '1. command' and joins with LF.",
         (['$ a','ok','$ b','$ a'],['a','b','a'],['b','a'],'1. b\n2. a'),
         ([],[],[],''),(['$ echo hi','$ echo hi','$ z'],['echo hi','echo hi','z'],['echo hi','z'],'1. echo hi\n2. z'))
pipeline("frame-metrics","gaps stalls worst",
         "gaps takes nondecreasing timestamp numbers and returns differences between consecutive values. stalls returns array of [zero based index,gap] for gaps > 16. worst takes those pairs and returns first largest pair, null if empty.",
         ([1,20,30,60],[19,10,30],[[0,19],[2,30]],[2,30]),([4],[],[],None),
         ([0,16,36,56],[16,20,20],[[1,20],[2,20]],[1,20]))
pipeline("source-owners","edited owners conflicts",
         "edited keeps objects with changed true. owners maps each record to sorted distinct strings from its people array. conflicts returns zero-based indices of arrays that do not have exactly one entry.",
         ([dict(changed=True,people=['b','a','a']),dict(changed=False,people=[])],[dict(changed=True,people=['b','a','a'])],[['a','b']],[0]),
         ([],[],[],[]),([dict(changed=True,people=p) for p in [['x','x'],[]]],[dict(changed=True,people=p) for p in [['x','x'],[]]],[['x'],[]],[1]))
pipeline("shutdown-policy","running ranked stopOrder",
         "running keeps service records where active true. ranked sorts services descending numeric depth then ascending name. stopOrder converts each record to 'stop NAME' returning array of strings.",
         ([dict(name='x',active=False,depth=3),dict(name='y',active=True,depth=2)],[dict(name='y',active=True,depth=2)],[dict(name='y',active=True,depth=2)],['stop y']),
         ([],[],[],[]),([dict(name=n,active=True,depth=d) for n,d in [('a',1),('z',2),('x',2)]],[dict(name=n,active=True,depth=d) for n,d in [('a',1),('z',2),('x',2)]],[dict(name=n,active=True,depth=d) for n,d in [('x',2),('z',2),('a',1)]],['stop x','stop z','stop a']))
projects.extend(transfer)
freeze()
