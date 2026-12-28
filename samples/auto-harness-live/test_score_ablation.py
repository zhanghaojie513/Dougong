from unittest import TestCase
from score_ablation import summarize

def fixture():
    return [dict(cold=dict(bits=[i>=3,True],tokens=100,seconds=10,prompt='cold'),
                 summary=dict(bits=[True,True],tokens=125,seconds=15,prompt='summary'),
                 strategy=dict(bits=[True,True],tokens=125,seconds=15,prompt='strategy')) for i in range(10)]

class AblationTests(TestCase):
    def test_gates_are_independent_and_inclusive(self):
        results=summarize(fixture())['comparisons']
        self.assertTrue(results['strategy-vs-cold']['eligible'])
        self.assertTrue(results['summary-vs-cold']['eligible'])
        self.assertFalse(results['strategy-vs-summary']['eligible'])

    def test_no_credit_when_baseline_missing(self):
        rows=fixture()
        del rows[0]['cold']['bits']
        score=summarize(rows)['comparisons']['summary-vs-cold']
        self.assertFalse(score['eligible'])
        self.assertEqual(2,score['scored']['wins'])
        self.assertEqual(9,score['changedPrompt']['n'])

    def test_identical_prompts_do_not_establish_transfer(self):
        rows=fixture()
        rows[0]['summary']['prompt']='cold'
        rows[1]['summary']['bits']=[True,False]
        score=summarize(rows)['comparisons']['summary-vs-cold']
        self.assertEqual(1,score['changedPrompt']['wins'])
        self.assertEqual(1,score['scored']['regressions'])
        self.assertFalse(score['eligible'])

    def test_overrun_or_missing_usage_blocks_eligibility(self):
        for field,value in [('seconds',15.01),('tokens',126),('tokens',None)]:
            rows=fixture()
            if value is None:
                del rows[0]['strategy'][field]
            else:
                rows[0]['strategy'][field]=value
            self.assertFalse(summarize(rows)['comparisons']['strategy-vs-cold']['eligible'])


class DisjointAuditTests(TestCase):
    def test_history_audit_detects_earlier_source_commits(self):
        import json
        from pathlib import Path
        from tempfile import TemporaryDirectory
        from audit_cohort_history import audit
        with TemporaryDirectory() as directory:
            folder=Path(directory)/'study-34'
            folder.mkdir()
            (folder/'reference.json').write_text(json.dumps({
                'issue-1':{'groups':[{'repo':'Python','fix':'5386e4900b83a7f26a46507f20a46b6c9bf25f77'}]},
                'issue-2':{'groups':[{'repo':'keon','fix':'0000000000000000000000000000000000000000'}]},
            }))
            self.assertEqual({'issue-1':[1]},audit(folder))

    def test_screened_post_hoc_analysis_forbids_promotion_and_duplicate_dispatch(self):
        from summarize_disjoint import screened
        def mk_rows(ids, prefix):
            out=[]
            for i,k in enumerate(ids):
                row=dict(id=k,fix=f'{prefix}-{k}')
                for arm in ('cold','summary','strategy'):
                    row[arm]=dict(bits=[True,True],tokens=100,seconds=10,prompt=arm,dispatch=f'{prefix}-{k}-{arm}')
                out.append(row)
            return out
        original=dict(model='glm-5.3-flash',seal='s1',rows=mk_rows([f'issue-{i}' for i in range(1,11)],'orig'))
        supplement=dict(model='glm-5.3-flash',seal='s2',rows=mk_rows(['issue-1','issue-2'],'sup'))
        result=screened(original,supplement,{'issue-1':[1],'issue-2':[13]})
        self.assertFalse(result['promotionAllowed'])
        self.assertEqual('post-hoc',result['analysis'])
        for pair in result['comparisons'].values():
            self.assertNotIn('eligible',pair)
        supplement['rows'][0]['cold']['dispatch']=original['rows'][2]['cold']['dispatch']
        with self.assertRaises(ValueError):
            screened(original,supplement,{'issue-1':[1],'issue-2':[13]})
