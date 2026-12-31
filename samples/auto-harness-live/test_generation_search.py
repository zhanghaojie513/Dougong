from unittest import TestCase
from generation_diagnosis import explain
import sys
from pathlib import Path
# The studies have independent fixture modules, so keep imports isolated.
from importlib.util import module_from_spec, spec_from_file_location

def load_study():
    directory=Path(__file__).resolve().parent/'generations'
    old={k:sys.modules.pop(k,None) for k in ('tasks','fixtures')}
    sys.path.insert(0,str(directory))
    try:
        spec=spec_from_file_location('study42',directory/'run.py')
        m=module_from_spec(spec)
        spec.loader.exec_module(m)
        return m
    finally:
        sys.path.pop(0)
        for k,v in old.items():
            sys.modules.pop(k,None)
            if v:sys.modules[k]=v

class GenerationTests(TestCase):
    def test_shared_edits_are_applied_at_original_offsets(self):
        study=load_study()
        lines=['a','b','c']
        first=study.normalized([dict(start=1,end=1,text='d\ne')],lines)
        second=study.normalized([dict(start=3,end=3,text='f')],lines)
        combined=list(study.variants([first,second]))
        self.assertEqual(['original','original','merge'],[v[0] for v in combined])
        self.assertEqual('d\ne\nb\nf',study.patch(lines,combined[-1][1]))
        self.assertEqual(2,len(list(study.variants([first,[(1,2,'x')]]))))
        with self.assertRaises(ValueError):study.normalized([dict(start=0,end=1,text='x')],lines)

    def test_mixed_effect_and_missing_execution_are_not_improvements(self):
        def option(form,bits,**kw):
            return dict(features=dict(Form=form),origin=0,bits=bits,**kw)
        row=dict(repo='example',repeat=0,options=[
            option('original',[True,False]),option('drop',[False,True],removed=0,effect=[-1,1]),
            option('drop',None,removed=1)])
        trace=explain(row,0)
        self.assertEqual('no_verified_candidate',trace['label'])
        self.assertEqual(['mixed','unknown'],[e['result'] for e in trace['interventions']])
        row['options'].append(option('merge',[True,True]))
        self.assertEqual('selection_miss',explain(row,0)['label'])

    def test_private_failure_never_changes_public_features(self):
        study=load_study()
        expected=[1,2,3]
        visible,bits=study.outcomes([1,2,None],expected)
        self.assertEqual([True,True],visible)
        self.assertIsNone(bits)
        self.assertEqual(visible,study.outcomes([1,2,0],expected)[0])

    def test_no_credit_for_repeated_flat_generations(self):
        study=load_study()
        arms={'cold':[0]*4,'public':[0]*4,'g1':[1]*4,'g2':[1]*4,'g3':[1]*4}
        rounds=[{k:dict(marks=v) for k,v in arms.items()} for _ in range(6)]
        costs=[dict(key='r0-12-0',tokens=10,seconds=1)]
        result=study.verdict(rounds,costs)
        self.assertEqual(12,result['tests']['g1']['ties'])
        self.assertFalse(result['eligible'])
