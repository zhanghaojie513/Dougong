"""Tamper rejection controls over parsed artifacts; never modifies model evidence."""
import copy
import sys
from pathlib import Path
from unittest.mock import patch
import audit_v2

root = Path(sys.argv[1])
assert audit_v2.audit(root)['Audit'] == 'PASS'
original_read = audit_v2.read

def attempt(name, mutate):
    def changed_read(path):
        data = original_read(path)
        if path == root / 'result.json':
            data = copy.deepcopy(data)
            mutate(data)
        return data
    with patch.object(audit_v2, 'read', side_effect=changed_read):
        try:
            audit_v2.audit(root)
        except AssertionError:
            print('PASS', name)
            return
    raise AssertionError('accepted falsified result: ' + name)

attempt('reject-fake-promotion', lambda r: r['Result'].update(Outcome=0))
attempt('reject-uncommitted-activation', lambda r: r['Active'].update(Revision=2))
attempt('reject-lost-session-pin', lambda r: r.update(OriginalSessionPinned=False))
attempt('reject-altered-execution-count', lambda r: r['Result'].update(TaskExecutions=15))
print('AUDIT V2 CONTROLS: 4/4; no evidence changes or model calls')
