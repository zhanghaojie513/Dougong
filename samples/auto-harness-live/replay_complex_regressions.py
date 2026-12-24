"""Replay original range-query diffs against a separate array oracle. No provider or policy changes."""
import hashlib
import json
import random
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parent / 'upstream'))
from verify import bitmap, score


def queries(seed=719):
    rng = random.Random(seed)
    args, expected = [], []
    for _ in range(100):
        array, updates = [0] * 8, []
        for _ in range(15):
            i, n = rng.randrange(8), rng.randrange(100)
            updates.append([i, n])
            array[i] = n
            left = rng.randrange(8)
            right = rng.randrange(left + 1, 9)
            args.append([updates.copy(), left, right])
            expected.append(max(array[left:right]))
    return args, expected


def evaluate(repo, group, revision, patch=None):
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp).resolve()
        path = root / group['path']
        path.parent.mkdir(parents=True)
        name = group['path'].split('/', 1)[1]
        path.write_bytes(subprocess.check_output(['git', '-C', repo, 'show', revision + ':' + name]))
        if patch is not None:
            subprocess.run(['git', 'apply', '--whitespace=nowarn'], input=patch, cwd=root, check=True)
        return score(root, group)


def main(root, pins):
    args, expected = queries()
    for line in pins.read_text().splitlines():
        digest, name = line.split()
        archive = root / Path(name).name
        if hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
            raise ValueError(archive)
        with ZipFile(archive) as z:
            reference, = [n for n in z.namelist() if n.endswith('/reference.json')]
            group, = json.loads(z.read(reference))['issue-1']['groups']
            if group['api'] != 'MaxFenwickTree' or group['repo'] != 'Python':
                raise ValueError('Unexpected diagnostic target')
            group['args'] = args
            repo = root / group['repo']
            if not all(bitmap(evaluate(repo, group, group['fix']), expected)):
                raise ValueError('Oracle disagrees with upstream')
            for arm in ('baseline', 'candidate'):
                diffs = [n for n in z.namelist() if '/issue-1/'+arm+'/' in n and n.endswith('/candidate.diff')]
                if not diffs:
                    print(archive.name, arm, 'no patch')
                    continue
                diff, = diffs
                actual = evaluate(repo, group, group['base'], z.read(diff))
                print(archive.name, arm, sum(bitmap(actual, expected)), '/', len(args))


if __name__ == '__main__':
    main(Path(sys.argv[1]).resolve(), Path(sys.argv[2]))
