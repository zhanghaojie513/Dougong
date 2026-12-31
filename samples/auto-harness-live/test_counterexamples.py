from pathlib import Path
import copy,importlib,sys,unittest

base=Path(__file__).resolve().parent
def load():
    old={k:sys.modules.pop(k,None) for k in ('run','prepare','environment','workspace','study','fixtures44','audit_counterexamples')}
    path=sys.path[:]
    try:return importlib.import_module('audit_counterexamples')
    finally:
        sys.path[:]=path
        for k,v in old.items():
            sys.modules.pop(k,None)
            if v:sys.modules[k]=v
audit=load()
s=audit.s

class CounterexampleTests(unittest.TestCase):
    def test_generated_partition_excludes_known_inputs(self):
        for t in s.tasks:
            feedback,blind=s.generate(t['public'],t['private'])
            all_inputs=feedback+blind+t['public']+t['private']
            self.assertEqual(len(all_inputs),len(set(map(s.encode,all_inputs))))
            self.assertTrue(feedback and blind)

    def test_counterexamples_distinguish_collateral_changes(self):
        reference=dict(inputs=['long','x','abc','q'],old=[0,0,0,0],new=[0,0,1,1])
        outputs=[1,1,0,2]
        errors=s.compare(reference,outputs,range(4))
        self.assertEqual({0:'regression',1:'regression',2:'unfixed',3:'divergent'},errors)
        witnesses=s.evidence(reference,outputs,errors)
        self.assertEqual(['q','x','abc'],[w['input'] for w in witnesses])

    @unittest.skipUnless(sys.platform=='darwin','macOS sandbox')
    def test_input_mutation_and_thrown_exception_are_observable(self):
        result=s.sandbox(source='module.exports=x=>{x.push(1);throw new TypeError()}',call='f(x)',inputs=[[],[]])
        self.assertEqual([dict(after=[1],error='TypeError')]*2,result)
        self.assertIsNone(s.sandbox(program='function transform(){return process.cwd()}',context={}))

    def test_private_failure_never_dispatches_another_retry(self):
        report=s.read(audit.docs/'report.json')
        rows=report['sdk']['rows']
        row=next(r for r in rows if r['Attempts'][-1]['Rejection']=='holdout rejected')
        row['Attempts'].append(copy.deepcopy(row['Attempts'][-1]))
        row['patches'].append(row['patches'][-1])
        row['bills'].append({})
        with self.assertRaisesRegex(ValueError,'private retry'):audit.verify(report)

    def test_no_discretionary_attempts_after_feedback_success(self):
        report=s.read(audit.docs/'report.json')
        row=next(r for g in report['study']['rounds'] for r in g if len(r['attempts'])==1)
        row['choices']['evidence']='evidence'
        with self.assertRaisesRegex(ValueError,'selection'):audit.verify(report)
