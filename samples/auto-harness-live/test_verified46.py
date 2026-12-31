import importlib
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

def load():
    names=('bench','live','evaluate','grade46','cascade','challenge','audit46')
    original={k:sys.modules.pop(k,None) for k in names}
    sys.path.insert(0,str(Path(__file__).parent/'verified46'))
    try:
        return tuple(importlib.import_module(k) for k in names)
    finally:
        sys.path.pop(0)
        for name,old in original.items():
            sys.modules.pop(name,None)
            if old:sys.modules[name]=old

bench,live,e,g,c,ch,audit=load()

class VerifiedTests(unittest.TestCase):
    def test_reference_disagreement_abstains(self):
        with patch.object(bench,'execute',return_value=[{'error':'RangeError'}]),patch.object(
                bench.subprocess,'check_output',return_value=b'[{"error":"TypeError"}]'):
            with self.assertRaisesRegex(ValueError,'engine mismatch'):
                bench.oracle(bench.tasks[0],[[1]])

    def test_reverse_replay_is_required(self):
        t=bench.tasks[0]
        ref=list(range(len(t['public']+t['guard'])))
        e.validate.cache_clear()
        try:
            with patch.object(e,'record',return_value=dict(code='old',expected=ref,libs='')),patch.object(
                    e,'execute',side_effect=[ref,ref]):
                self.assertFalse(e.validate(0,'new'))
        finally:e.validate.cache_clear()

    def test_failed_or_partial_execution(self):
        self.assertEqual('xx',g.bitmap(None,[1,2]))
        self.assertEqual('xx',g.bitmap([1],[1,2]))
        self.assertEqual('0',g.bitmap([True],[1]))

    def test_transfer_requires_unique_nonoverlapping_context(self):
        self.assertIsNone(e.apply('aaa',[dict(old='a',new='b')]))
        self.assertIsNone(e.apply('abcd',[dict(old='abc',new='d'),dict(old='cd',new='z')]))
        rules=e.induce('alpha before omega','alpha after omega')
        self.assertTrue(rules)
        self.assertTrue(all(e.transfer('alpha before omega',r)=='alpha after omega' for r in rules))

    def test_unseen_mutations_are_reproducible(self):
        for t in bench.tasks:
            xs=ch.mutations(t)
            self.assertTrue(xs)
            self.assertEqual(xs,ch.mutations(t))
            self.assertTrue(set(map(e.encode,xs)).isdisjoint(map(e.encode,t['public']+t['guard'])))

    def test_duplicate_repeats_are_not_independent_wins(self):
        rows=[dict(index=i,rep=j,bill=dict(tokens=2,seconds=1),bank={'g3':'hit'},
              marks=dict(direct=False,g1=False,g2=i==6,g3=i<9)) for i in range(6,16) for j in range(2)]
        v=e.verdict(rows,[])
        self.assertEqual((3,0.125,False),(v['wins'],v['p'],v['eligible']))
        rows[0]['bill']['tokens']=None
        self.assertFalse(e.verdict(rows,[])['efficient'])

    def test_metering_for_routing(self):
        def result(cost,ok):return [dict(bill=dict(tokens=cost),accepted=ok)]
        self.assertEqual([1,0],c.order([result(10,True),result(4,True)]))
        self.assertEqual([0,1],c.order([result(10,True),result(None,True)]))
