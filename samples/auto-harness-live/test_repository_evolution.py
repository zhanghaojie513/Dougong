from pathlib import Path
from unittest import TestCase
from copy import deepcopy
import sys

sys.path.insert(0,str(Path(__file__).resolve().parent/'evolve'))
from evolve.run import gate
sys.path.pop(0)

def fixture():
    groups=[]
    for _ in range(2):
        for cohort in range(2):
            rows=[]
            for task in range(4):
                arms={c:dict(bits=[True,c=='a' or task==0],seconds=1,tokens=10) for c in 'cfa'}
                rows.append(dict(repo=str(4*cohort+task),arms=arms))
            groups.append(rows)
    return groups

class EvolutionTests(TestCase):
    def setUp(self):
        self.groups=fixture()
        self.learning=dict(seconds=2,tokens=10,complete=True)

    def test_repeated_repositories_are_one_sign_test_unit(self):
        score=gate(self.groups,self.learning)
        self.assertTrue(score['eligible'])
        self.assertEqual(score['comparisons']['c']['wins'],6)
        self.assertEqual(score['comparisons']['f']['p'],1/64)
        one=[self.groups[0]]*4
        self.assertFalse(gate(one,self.learning)['eligible'])

    def test_training_cost_and_incomplete_usage_veto(self):
        for delta in [dict(tokens=1000),dict(seconds=100),dict(complete=False)]:
            self.assertFalse(gate(self.groups,self.learning|delta)['eligible'])
        del self.groups[0][0]['arms']['f']['tokens']
        self.assertFalse(gate(self.groups,self.learning)['eligible'])

    def test_no_promotion_for_one_flat_round_or_regression(self):
        groups=deepcopy(self.groups)
        for item in groups[-1]:
            item['arms']['f']['bits']=[True,True]
        self.assertFalse(gate(groups,self.learning)['eligible'])
        self.groups[0][0]['arms']['a']['bits']=[True,False]
        self.assertFalse(gate(self.groups,self.learning)['eligible'])
