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
