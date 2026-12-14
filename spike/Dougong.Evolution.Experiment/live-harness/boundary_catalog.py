#!/usr/bin/env python3
"""Pin new historical scenarios and original reserved tasks. No models or mutations of old catalogs."""
import hashlib
import json
import subprocess
from pathlib import Path

repo = Path(__file__).resolve().parents[3]


def git(*args):
    return subprocess.check_output(["git", *args], cwd=repo).decode()

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

def pin(revision, path):
    data = subprocess.check_output(["git", "show", revision + ":" + path], cwd=repo)
    return dict(Path=path, Blob=git("rev-parse", revision + ":" + path).strip(), Sha256=digest(data))

def files(revision, directory):
    return [p for p in git("ls-tree", "-r", "--name-only", revision, directory).splitlines() if p.endswith(".cs")]

terminal = "src/Dougong.Cli/Terminal/"
agent = "src/Dougong.Agent/"

def add(tasks, root, packages, name,rev,path,support,contract,setup,public,probe,acceptance,surface=None):
    after=git('rev-parse',rev).strip()
    before=git('rev-parse',rev+'^').strip()
    code = """using System.Text.Json;
using """ + ('Dougong.Agent' if path.startswith(agent) else 'Dougong.Cli.Terminal' if path.startswith(terminal) else 'Dougong.Kernel' if path.startswith('src/Dougong.Kernel/') else 'Dougong.Ai') + """;
var checks = new List<object>();
void Check(string name,string input,string expected,Func<string> observe)
{
    string actual;
    try { actual=observe(); } catch(Exception e){actual=e.GetType().Name;}
    checks.Add(new {Name=name,Passed=actual==expected,Expected=input+" => "+expected,Actual=actual});
}
""" + setup + '\n'
    def names(data): return [k for k,_,_ in data]
    def fails(data): return [k for k,_,_ in data if not k.startswith('keep-')]
    for group, cases in [('public',public),('probe',probe),('acceptance',acceptance)]:
        code += 'if (args[0] is "'+group+'"' + (' or "probe"' if group=='public' else '') + ')\n{\n'
        for label,expr,value in cases:
            code+=f'    Check("{label}",{json.dumps(expr)},{json.dumps(value)},()=>{expr});\n'
        code+='}\n'
    code+='Console.WriteLine(JsonSerializer.Serialize(checks));\n'
    driver=root/'drivers'/(name+'.cs.txt')
    driver.write_text(code)
    tasks.append(dict(Id=name,Split='development',Family=name,IndependenceGroup=after,Before=before,After=after,
        TargetBefore=pin(before,path),TargetAfter=pin(after,path),SupportRevision=after,SupportFiles=[pin(after,p) for p in support if p!=path],
        Contract=contract,Driver='drivers/'+driver.name,DriverSha256=digest(driver.read_bytes()),Packages=packages,
        **(dict(Examples=[expr+" => "+val for _,expr,val in public+probe]) if packages else {}),
        **(dict(PublicSurface=surface) if surface else {}),
        Cases=dict(public=names(public),probe=names(public+probe),acceptance=names(acceptance)),
        ExpectedBeforeFailures=dict(public=fails(public),probe=fails(public+probe),acceptance=fails(acceptance))))


def writer(folder, packages):
    from functools import partial
    root = repo/'spike/Dougong.Evolution.Experiment'/folder
    (root/'drivers').mkdir(parents=True, exist_ok=True)
    tasks = []
    return partial(add, tasks, root, packages), partial(finish, tasks, root)


def finish(tasks, root):
    catalog=json.loads((root.parent/'corpus-boundary/catalog.json').read_text())['Tasks']
    old=[next(item for item in catalog if item['Id']==name) for name in ['preview-limit','scalar-status','plan-readonly','stream-sentinels']]
    for t in old[:2]: t['Driver']='../corpus-boundary/'+t['Driver']
    data=json.dumps(dict(Tasks=tasks+old),ensure_ascii=False,indent=2).encode()
    (root/'catalog.json').write_bytes(data)
    print(digest(data))
