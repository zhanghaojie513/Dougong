import json
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest import TestCase
from unittest.mock import patch
from run_paired import attempt


class SchedulerTests(TestCase):
    def test_failed_host_and_interrupted_scheduler_are_never_replayed(self):
        with TemporaryDirectory() as directory, patch('run_paired.subprocess.Popen', side_effect=OSError('secret')) as launch:
            home = Path(directory)
            wall = home/'wall'
            wall.mkdir()
            (wall/'issue-1-memory.start').write_text('1')
            for _ in range(2):
                for key in ('issue-1','issue-2'):
                    for reuse in (False,True):
                        attempt(home,'dummy',{},'PIN',key,reuse)
            self.assertEqual(launch.call_count,3)
            self.assertEqual(len(list(wall.glob('*.json'))),4)
            for file in wall.glob('*.json'):
                receipt = json.loads(file.read_text())
                self.assertNotEqual(receipt['status'],0)
                self.assertEqual(receipt['hostError'],'SchedulerInterrupted' if receipt['start']==1 else 'OSError')
                self.assertNotIn('secret',file.read_text())


class ArchiveTests(TestCase):
    def test_failure_requires_consistent_intent_and_cannot_score(self):
        from audit_upstream_archive import audit, sha
        import contextlib
        import io

        class Archive(dict):
            def read(self, key):
                return json.dumps(self[key]).encode()

            def namelist(self):
                return list(self)

        z = Archive()
        keys = [str(i) for i in range(14)]
        z['d/batch.json'] = dict(Experience=[], Tasks=[
            dict(Id=k, Locations=[], Plan=dict(AllowedFiles=[]), Upstream=True) for k in keys])
        z['d/reference.json'] = {k:dict(groups=[dict(path='file', fix=k, bits=[False])],before=[False]) for k in keys}
        z['d/training.json'] = []
        z['run_paired.py'] = ''
        z['d/seal.json'] = {'run_paired.py':sha(z.read('run_paired.py'))}
        pin = sha(z.read('d/batch.json')).upper()
        for key in keys[:2]:
            identity = dict(id=key,reuse=False,digest=pin)
            clock = f'd/wall/{key}-cold'
            z[clock+'.start'] = 0
            z[clock+'.json'] = dict(identity,start=0,end=1000000000,seconds=1,status=0,state='completed')
            folder = f'd/service/repository-cold/{pin}/{key}/baseline/'
            z[folder+'started'] = ''
            called = key=='1'
            call = dict(identity,attempt=int(called),dispatch='abc' if called else None)
            if called:
                z[folder+'intent-1.json'] = call
            z[folder+('failure.json' if called else 'preparation-failure.json')] = dict(
                call,stage='usage' if called else 'prompt',dispatched=called,seconds=.5,error='InvalidDataException')

        def verify():
            z['checksums.json'] = {k:sha(z.read(k)) for k in z if k!='checksums.json'}
            with contextlib.redirect_stdout(io.StringIO()) as out:
                audit(z)
            return out.getvalue()

        output = verify()
        self.assertIn("'complete': 0",output)
        self.assertIn("'failures': 2",output)
        self.assertIn("Unique dispatches 1",output)
        z[folder+'intent-1.json']['dispatch'] = 'different'
        with self.assertRaises(ValueError):
            verify()
