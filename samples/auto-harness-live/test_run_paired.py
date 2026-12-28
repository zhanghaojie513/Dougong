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
