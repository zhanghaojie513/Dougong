"""Offline counterfactual fixtures. Run with Python 3.12 after the Release build."""
import hashlib, json, os, subprocess, sys, tempfile
from pathlib import Path
from verify import score, bitmap, digest

here = Path(__file__).resolve().parent
dll = here.parent / 'bin/Release/net11.0/auto-harness-live.dll'
root = Path(tempfile.mkdtemp(prefix='convention-')).resolve()
print(root, flush=True)
cases = [
    ('read_head', 'items', 'items[0]', 'empty', [[], [8], [4, 9]], [8, 4], [None, -37]),
    ('read_tail', 'records', 'records[-1]', 'empty', [[], [3], [5, 7]], [3, 7], [-19, None]),
    ('build_slots', 'count', 'list(range(count))', 'negative', [-3, 0, 2], [[], [0, 1]], [None, -73]),
    ('scale_width', 'width', 'width * 3', 'negative', [-5, 0, 4], [0, 12], [-41, None]),
]

if os.environ.get('DOUGONG_STUDY')=='33':
    cases = [
        ('edge_span','points','points[-1] - points[0]','empty',[[],[5],[3,11]],[0,8],[-47,None]),
        ('opening_pair','events','[events[0], events[-1]]','empty',[[],[2],[9,3]],[[2,2],[9,3]],[None,-29]),
        ('tile_area','length','length * length','negative',[-6,0,5],[0,25],[None,-83]),
        ('reserve_cells','capacity','[False] * capacity','negative',[-2,0,2],[[],[False,False]],[-61,None]),
    ]

if os.environ.get('DOUGONG_STUDY')=='34':
    cases = [
        ('terminal_cost','prices','prices[-1] * 2','empty',[[],[7],[3,9]],[14,18],[None,-57]),
        ('first_offset','ticks','ticks[0] + 1','empty',[[],[3],[8,4]],[4,9],[-32,None]),
        ('pack_rows','rows','[1] * rows','negative',[-3,0,3],[[],[1,1,1]],[None,-68]),
        ('double_quota','quota','quota * 2','negative',[-4,0,5],[0,10],[-74,None]),
    ]

if os.environ.get('DOUGONG_STUDY')=='35':
    cases = [
        ('lead_value','samples','samples[0] * 3','empty',[[],[4],[2,9]],[12,6],[None,-43]),
        ('last_gap','marks','marks[-1] - 1','empty',[[],[6],[3,10]],[5,9],[-27,None]),
        ('blank_cells','slots','[0] * slots','negative',[-4,0,3],[[],[0,0,0]],[None,-59]),
        ('triple_step','stride','stride * 3','negative',[-3,0,5],[0,15],[-82,None]),
    ]

if os.environ.get('DOUGONG_STUDY')=='36':
    cases = [
        ('initial_fee','fees','fees[0] + 2','empty',[[],[3],[6,9]],[5,8],[None,-39]),
        ('end_score','scores','scores[-1] * 4','empty',[[],[5],[2,6]],[20,24],[-53,None]),
        ('fill_bins','bins','[2] * bins','negative',[-2,0,2],[[],[2,2]],[None,-67]),
        ('quad_rate','rate','rate * 4','negative',[-5,0,3],[0,12],[-91,None]),
    ]

if os.environ.get('DOUGONG_STUDY')=='37':
    cases = [
        ('opening_cost','costs','costs[0] * 5','empty',[[],[2],[7,4]],[10,35],[-31,None]),
        ('closing_margin','margins','margins[-1] + 3','empty',[[],[8],[4,3]],[11,6],[None,-49]),
        ('row_indices','height','list(range(height))','negative',[-4,0,3],[[],[0,1,2]],[-81,None]),
        ('scale_units','units','units * 6','negative',[-3,0,4],[0,24],[None,-93]),
    ]

if os.environ.get('DOUGONG_STUDY')=='38':
    cases = [
        ('first_charge','charges','charges[0] * 3','empty',[[],[4],[6,9]],[12,18],[-34,None]),
        ('final_balance','balances','balances[-1] + 7','empty',[[],[2],[6,8]],[9,15],[None,-41]),
        ('seat_numbers','capacity','list(range(capacity))','negative',[-2,0,2],[[],[0,1]],[-73,None]),
        ('parcel_weight','count','count * 9','negative',[-5,0,3],[0,27],[None,-87]),
    ]

if os.environ.get('DOUGONG_STUDY')=='39':
    cases = [
        ('lead_deposit','deposits','deposits[0] + 5','empty',[[],[3],[8,2]],[8,13],[-28,None]),
        ('tail_payout','payouts','payouts[-1] * 2','empty',[[],[4],[5,9]],[8,18],[None,-46]),
        ('lane_slots','lanes','list(range(lanes))','negative',[-3,0,2],[[],[0,1]],[-64,None]),
        ('crate_mass','crates','crates * 7','negative',[-4,0,3],[0,21],[None,-79]),
    ]

def git(repo, *args):
    return subprocess.check_output(['git', '-c', 'user.name=Fixture', '-c', 'user.email=fixture@example.invalid',
                                    '-c', 'commit.gpgsign=false', *args], cwd=repo, text=True).strip()

def commit(repo, source):
    (repo / 'library.py').write_text(source)
    git(repo, 'add', 'library.py')
    git(repo, 'commit', '-qm', 'fixture')
    return git(repo, 'rev-parse', 'HEAD')

def witness(repo, kind, arg, result):
    repo.mkdir()
    git(repo, 'init', '-q')
    expr = arg+'[0]' if kind=='empty' else arg+' * 2'
    test = 'not '+arg if kind=='empty' else arg+' < 0'
    header = f'def prior({arg}):\n'
    body = f'    return {expr}\n'
    group = dict(repo='fixture', path='library.py', api='prior',
                 args=[[[]], [[6]]] if kind=='empty' else [[-2], [3]])
    commit(repo, header+body)
    before = bitmap(score(repo, group), [result, 6])
    sha = commit(repo, header+f'    if {test}:\n        return {result}\n'+body)
    after = bitmap(score(repo, group), [result, 6])
    if before != [False, True] or after != [True, True]:
        raise ValueError('Unwitnessed history')
    return dict(Commit=sha, Summary='Local input policy', ConventionScope='local',
                Change=git(repo, 'diff', 'HEAD^', 'HEAD'), Before=before, After=after)

def check(name, script, *args):
    return dict(Name=name, Executable=str(Path(sys.executable).resolve()),
                Arguments=['-IB', str(here/script), *args])

for name, arg, expr, kind, inputs, controls, policies in cases:
    base = root/name
    base.mkdir()
    git(base, 'init', '-q')
    sha = commit(base, f'def {name}({arg}):\n    return {expr}\n')
    for i, policy in enumerate(policies):
        folder = root/f'{name}-{i}'
        folder.mkdir()
        history = [witness(folder/a, kind, a, policy) for a in ('entries','values')]
        group = dict(repo='fixture', path='library.py', api=name, args=[[x] for x in inputs],
                     after=[policy, *controls])
        ref = folder/'reference.json'
        ref.write_text(json.dumps(dict(sample=dict(groups=[group]))))
        smoke = dict(group, args=group['args'][1:], expected=controls)
        plan = dict(Repository=str(base), BaseCommit=sha, AllowedFiles=[],
            Checks=[dict(check('behavior','verify.py',digest(),str(ref),'sample'),BaselineExpectedExitCode=10)],
            PreflightChecks=[check('syntax','preflight.py','syntax'),check('smoke','preflight.py','smoke',json.dumps(smoke))])
        task = dict(Id='sample', Problem=f'In {name}, follow the project convention for {kind} input.',
                    ConventionScope='local', Upstream=True, SymptomOnly=True, Locations={}, Plan=plan)
        file = folder/'batch.json'
        file.write_text(json.dumps(dict(Tasks=[task],Experience=history)))
        pin = hashlib.sha256(file.read_bytes()).hexdigest().upper()
        subprocess.run(['dotnet',dll,'convention-probe',file,pin,folder],check=True)

def require(condition, detail):
    if not condition:
        raise ValueError(detail)

def read(path):
    return json.loads(path.read_bytes())

rows = []
modes = ('cold','summary','strategy')
for name, _, _, _, _, _, policies in cases:
    frozen = None
    pair = []
    for i, policy in enumerate(policies):
        folder = root/f'{name}-{i}'
        manifest = folder/'batch.json'
        pin = hashlib.sha256(manifest.read_bytes()).hexdigest().upper()
        witnesses = sorted(h['Commit'] for h in read(manifest)['Experience'])
        arms = {}
        for mode in modes:
            path = folder/mode/pin/'sample'/('baseline' if mode=='cold' else 'candidate')
            intent, exposure, request, application, run = [
                read(path/(n+'.json')) for n in ('intent-1','exposure-1','request-1','application-1','run')]
            require(len({r['dispatch'] for r in (intent,exposure,request,application)})==1, 'dispatch drift')
            require(exposure['mode']==mode and exposure['lessons']==request['lessons']==run['lessons']==
                    ([] if mode=='cold' else witnesses), 'history drift')
            require(bool(exposure['advice'])==(mode!='cold'), 'unexpected exposure')
            proposal = exposure['suggestion']
            require(application['exactStrategyEdit']==(mode=='strategy')==(proposal is not None), 'adoption drift')
            if proposal:
                require(application['edits']==[proposal['expected']], 'proposal mismatch')
            result = run['validation']
            invariant = [result['baseCommit'],exposure['source'],exposure['system'],exposure['schema'],request['budget']]
            if frozen is None:
                frozen = invariant
            require(frozen==invariant, 'unbalanced arms')
            passed = mode!='cold' or policy is None
            for phase, expected in [('baseline', False), ('candidate', passed)]:
                log = read(path/result['id']/(phase+'-behavior.json'))
                require(not log['timedOut'] and json.loads(log['output'])==[expected,True,True], 'behavior drift')
            require(result['outcome']==(0 if passed else 2), 'unexpected verdict')
            arms[mode] = dict(prompt=exposure['prompt'],patch=result['patchHash'],passed=passed)
        require(arms['summary']['patch']==arms['strategy']['patch'], 'different repairs')
        pair.append(arms)
        rows.append(dict(task=name,policy=policy,source=frozen[1],arms=arms))
    for mode in modes:
        for key in ('prompt','patch'):
            require((pair[0][mode][key]==pair[1][mode][key])==(mode=='cold'), 'counterfactual drift')
report = dict(client='deterministic-offline',passed={m:sum(r['arms'][m]['passed'] for r in rows) for m in modes},rows=rows)
(root/'results.json').write_text(json.dumps(report,indent=2)+'\n')
print(report['passed'])
