"""Collect RepositoryRepairTask.Coverage in an isolated, trusted unittest checkout."""
import contextlib
import json
from pathlib import Path
import subprocess
import sys
import unittest

def collect(names):
    root=Path.cwd().resolve()
    def git(*args):
        return subprocess.check_output(['git',*args]).decode().strip()
    def revision():
        if Path(git('rev-parse','--show-toplevel')).resolve()!=root or git('status','--porcelain'):
            raise ValueError('Run from a clean checkout root')
        return git('rev-parse','HEAD')
    commit=revision()
    paths={str(root/p):p for p in git('ls-files','-z','--','*.py').split('\0') if p}
    if len(set(names))!=len(names) or not 2<=len(names)<=256:
        raise ValueError('Supply distinct test ids')
    traces=[]
    for name in names:
        suite=unittest.defaultTestLoader.loadTestsFromName(name)
        if suite.countTestCases()!=1:raise ValueError(name)
        seen={}
        def trace(frame,event,arg):
            path=paths.get(frame.f_code.co_filename)
            if path is None:return None
            if event=='line':seen.setdefault(path,set()).add(frame.f_lineno)
            return trace
        result=unittest.TestResult()
        old=sys.gettrace()
        try:
            sys.settrace(trace)
            suite.run(result)
        finally:sys.settrace(old)
        if result.testsRun!=1 or result.errors or result.skipped or result.expectedFailures or result.unexpectedSuccesses or not seen:
            raise ValueError('Unsupported test outcome '+name)
        traces.append(dict(Id=name,Passed=result.wasSuccessful(),Lines={k:sorted(v) for k,v in seen.items()}))
        if revision()!=commit:raise ValueError('Checkout changed')
    if len({t['Passed'] for t in traces})!=2:raise ValueError('Require a failure and a control')
    return dict(BaseCommit=commit,Tests=traces)

if __name__=='__main__':
    sys.path.insert(0,str(Path.cwd()))
    with contextlib.redirect_stdout(sys.stderr):
        coverage=collect(sys.argv[1:])
    print(json.dumps(coverage,sort_keys=True))
