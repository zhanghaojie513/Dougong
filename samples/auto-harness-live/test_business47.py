import importlib
import sys
import unittest
from unittest.mock import patch
from pathlib import Path

def load():
    modules=('bench','live','common47','evolve47','grade47','audit47')
    previous={k:sys.modules.pop(k,None) for k in modules}
    path=sys.path[:]
    try:
        sys.path.insert(0,str(Path(__file__).parent/'business47'))
        return importlib.import_module('audit47'),importlib.import_module('evolve47')
    finally:
        sys.path[:]=path
        for k,v in previous.items():
            sys.modules.pop(k,None)
            if v:sys.modules[k]=v

audit,e=load()

class BusinessStudyTests(unittest.TestCase):
    def test_public_report(self):
        self.assertEqual(audit.combined(),audit.read(audit.report/'combined.json'))

    def test_replay_rejects_missing_pair_and_bad_score(self):
        data=audit.read(audit.report/'report.json')
        data['held'][0]['passed']=not data['held'][0]['passed']
        with self.assertRaisesRegex(ValueError,'score'):audit.verify(data,0,7)
        data['held'].pop()
        with self.assertRaisesRegex(ValueError,'paired'):audit.verify(data,0,7)

    def test_truncated_valid_looking_text_is_never_applied(self):
        obj=dict(intent=dict(input='',dispatch='opaque'),
                 result=dict(text='def a(): return 1',stop='max_tokens',model=e.model,input=25,output=8192,seconds=5))
        with patch.object(e,'read',side_effect=[obj,obj['intent']]),patch.object(e,'digest',return_value=''):
            text,bill=e.dispatch('ignored','system',{},8192,False)
        self.assertEqual('',text)
        self.assertEqual(8217,bill['tokens'])

    def test_only_complete_retry_is_scored(self):
        task=dict(public=[[1],[0]],expected=[{'value':2},{'value':0}],issue='example')
        with patch.multiple(e,create=True,tasks=[task],sources=['def f(x):return x'],original=[[]]),patch.object(
                e,'dispatch',side_effect=[('',dict(stop='max_tokens',error=None)),
                ('def f(x):return x*2',dict(stop='end_turn',error=None))]) as send,patch.object(
                e,'probe',side_effect=[task['expected'],task['expected'][::-1]]) as run:
            row,_,_=e.attempt(0,0,0,'',False)
        self.assertTrue(row['accepted'])
        self.assertEqual(2,len(row['bills']))
        self.assertEqual([8192,16384],[call.args[3] for call in send.call_args_list])
        self.assertEqual(2,run.call_count)

    def test_reject_changed_signature_and_top_level_code(self):
        for bad in ('def f(y):return y','def f(x):return 3\nprint(3)','def f(x):import os'):
            self.assertIsNone(e.candidate('def f(x):return x',bad))
