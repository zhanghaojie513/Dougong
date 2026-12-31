import unittest
from selective48 import audit48 as audit

class PairedAccountingTests(unittest.TestCase):
    def setUp(self):
        self.base=audit.read(audit.published/'report.json')
        self.extra=audit.read(audit.published/'revision.json')

    def test_shared_failed_dispatch_remains_unmetered(self):
        bills=audit.audit(self.base,self.extra)
        self.assertFalse(audit.count(bills)['complete'])
        self.assertEqual(1,sum(b['tokens'] is None for b in bills))

    def test_local_reuse_cannot_claim_free_training(self):
        self.extra['arms'][3]['costs']['calls']-=1
        with self.assertRaisesRegex(ValueError,'revision cost'):
            audit.audit(self.base,self.extra)

    def test_unknown_fallback_cannot_count_as_win(self):
        self.extra['chosen'][0]['passed'][3]=not self.extra['chosen'][0]['passed'][0]
        with self.assertRaisesRegex(ValueError,'fallback'):
            audit.audit(self.base,self.extra)
