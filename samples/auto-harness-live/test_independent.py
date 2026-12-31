import importlib,sys,unittest
from pathlib import Path

def load():
    old={k:sys.modules.pop(k,None) for k in ('run','prepare','environment','workspace','fixtures44','contract','grade','evolve45','audit_independent')}
    path=sys.path[:]
    try:return importlib.import_module('audit_independent')
    finally:
        sys.path[:]=path
        for k,v in old.items():
            sys.modules.pop(k,None)
            if v:sys.modules[k]=v
audit=load()
g=audit.g

class IndependentTests(unittest.TestCase):
    def test_abstain_without_agreement_and_control(self):
        a=[dict(value=3),dict(value=4)]
        old=[dict(value=1),dict(value=2)]
        self.assertFalse(g.consensus(a,a,old)['usable'])
        self.assertFalse(g.consensus(a,[None,None],old)['usable'])
        self.assertFalse(g.consensus(old,old,old)['usable'])
        a[0]=old[0]
        claim=g.consensus(a,a,old)
        self.assertTrue(g.verify(claim,a))
        self.assertFalse(g.verify(claim,old))

    def test_decoding_requires_observed_anchor(self):
        values=[dict(value='"x"'),dict(value='"y"')]
        self.assertEqual(values,g.normalized(values,[dict(value='a'),dict(value='b')]))
        self.assertEqual([dict(value='x'),dict(value='y')],g.normalized(values,[dict(value='x'),dict(value='b')]))

    def test_unique_non_overlapping_edits(self):
        self.assertIsNone(g.apply('abcabc',[dict(old='ab',new='x')]))
        self.assertIsNone(g.apply('abc',[dict(old='ab',new='x'),dict(old='bc',new='y')]))
        self.assertEqual('aXz',g.apply('abc',[dict(old='b',new='X'),dict(old='c',new='z')]))

    def test_preserves_accepted_patch_against_new_failure(self):
        self.assertEqual('old',g.select('old',dict(accepted=False,patch='invalid')))
        self.assertEqual('old',g.select('old',dict(accepted=True,patch='other')))
        self.assertIsNone(g.select(None,dict(accepted=False,patch='invalid')))

    def test_audit_detects_score_and_incumbent_drift(self):
        for field in ['score','incumbent']:
            report=g.read(g.docs/'report.json')
            if field=='score':
                r=report['rows'][7]['attempts']['direct']
                r['passed']=not r['passed']
            else:report['rows'][0]['snapshots'][-1]='wrong'
            with self.assertRaises(ValueError):audit.audit(report)
