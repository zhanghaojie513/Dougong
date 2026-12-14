import unittest
from freeze_samples import classify


class SampleClassificationTests(unittest.TestCase):
    def facts(self):
        return {"Tokens": 100, "Submitted": False, "TerminalReason": "max_tokens", "NativeCompleted": True,
                "RequestsUsed": 3, "ReviewCallsUsed": 0, "MaximumRequests": 12,
                "MaximumSeconds": 420, "ElapsedSeconds": 200, "SourceHash": "fresh"}

    def test_real_terminal_failure_requires_unused_evidence_and_original_budget(self):
        facts = self.facts()
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": True}, set(), set(), "new")[0], "independent-truncation-failure")
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": True}, {"fresh"}, set(), "new")[1], "candidate-generation-checkpoint-duplicate")
        facts["RequestsUsed"] = 11
        facts["ReviewCallsUsed"] = 1
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": True}, set(), set(), "new")[1], "original-continuation-budget-exhausted")

    def test_later_submitted_truncation_is_not_an_independent_failure(self):
        facts = self.facts()
        facts["Submitted"] = True
        result = {"Completed": True, "Passed": True, "Checks": [{"Passed": True}]}
        self.assertEqual(classify(facts, result, {"HasTerminalSignal": True}, set(), set(), "new")[0], "normal-protection")
        result["Passed"] = False
        self.assertEqual(classify(facts, result, {"HasTerminalSignal": True}, set(), set(), "new")[0], "other-observed-failure")

    def test_unknown_usage_and_interrupted_transport_cannot_become_failures(self):
        facts = self.facts()
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": False}, set(), set(), "new")[0], "ineligible")
        facts["Tokens"] = None
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": True}, set(), set(), "new")[0], "ineligible")

    def test_plain_text_completion_is_not_evidence_of_truncation(self):
        facts = self.facts()
        facts["TerminalReason"] = "end_turn"
        self.assertEqual(classify(facts, {}, {"HasTerminalSignal": True}, set(), set(), "new")[1], "not-final-native-truncation")


if __name__ == "__main__":
    unittest.main()
