import copy
import importlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

base=Path(__file__).resolve().parent

def load():
    old={k:sys.modules.pop(k,None) for k in ('run','workspace','environment','prepare','audit_autopatch')}
    path=sys.path[:]
    try:return importlib.import_module('audit_autopatch')
    finally:
        sys.path[:]=path
        for k,v in old.items():
            sys.modules.pop(k,None)
            if v:sys.modules[k]=v

audit=load()
host=audit.h

class AutopatchTests(unittest.TestCase):
    def test_cross_file_real_unittest_trace(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            def git(*args):return host.git(root,*args)
            git('init','-q')
            (root/'entry.py').write_text('from helper import f\ndef entry(x):\n    return f(x)\n')
            (root/'helper.py').write_text('def f(x):\n    if x:\n        return 2\n    return 0\n')
            (root/'test_run.py').write_text('import unittest\nfrom entry import entry\nclass Test(unittest.TestCase):\n'
                '    def test_a(self): self.assertEqual(entry(1),1)\n    def test_b(self): self.assertEqual(entry(0),0)\n')
            git('add','.')
            git('-c','user.name=Local','-c','user.email=test@example.com','-c','commit.gpgsign=false','commit','-qm','fixture')
            cmd=[sys.executable,'-IB',base/'collect_coverage.py','test_run.Test.test_a','test_run.Test.test_b']
            result=json.loads(subprocess.check_output(cmd,cwd=root))
            self.assertEqual(git('rev-parse','HEAD').decode().strip(),result['BaseCommit'])
            self.assertEqual([False,True],[t['Passed'] for t in result['Tests']])
            self.assertEqual([2,3],result['Tests'][0]['Lines']['helper.py'])
            self.assertEqual([3],result['Tests'][1]['Lines']['entry.py'])
            (root/'helper.py').write_text('')
            self.assertNotEqual(0,subprocess.run(cmd,cwd=root,capture_output=True).returncode)

    def test_patch_boundary(self):
        tree=({'a.py':'def f(x):\n    return x\nother=2\n'},)
        site=dict(path='a.py',start=1,end=2)
        for body in ('def f(y): return 1','def g(x): return 2','def f(x): return x',
                     'def f(x): import os','def f(x): return 0\nother=0'):
            with self.assertRaises(ValueError):host.apply(tree,site,body)
        self.assertEqual('def f(x): return 3\nother=2\n',host.apply(tree,site,'def f(x): return 3'))

    @unittest.skipUnless(sys.platform=='darwin','Requires sandbox-exec')
    def test_generated_program(self):
        self.assertEqual(['abc'],host.transform('function transform({source}){return source.trim()}',' abc ',[]))
        self.assertEqual([],host.transform('function transform(){return process.env.HOME}','',[]))

    def test_public_choices_and_banks(self):
        report=host.read(audit.docs/'report.json')
        row=copy.deepcopy(report['study']['rounds'][0][0])
        task=host.tasks[row['index']]
        audit.validate(row,task,report['study']['banks'])
        row['choices']['retry']=None
        with self.assertRaises(ValueError):audit.validate(row,task,report['study']['banks'])
        row=report['confirmation']['rows'][8]
        with self.assertRaises(ValueError):audit.validate(row,host.read(base/'confirmation.json')[8],[[],[],[]])

    def test_gate_rejects_incomplete_or_reused_dispatch(self):
        data=host.read(audit.docs/'report.json')['study']
        decision=host.gate(data['train'],data['rounds'])
        self.assertFalse(decision['eligible'])
        self.assertEqual(18,sum(decision['tests']['direct'][k] for k in ('wins','losses','ties')))
        bills=data['train'][0]['bills']
        bills[0]['dispatch']=bills[1]['dispatch']
        with self.assertRaises(ValueError):host.gate(data['train'],data['rounds'])
