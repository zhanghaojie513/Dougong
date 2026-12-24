"""Compare every archived clone submission against the expanded historical checks. No provider calls."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parent / "upstream"))
from verify import bitmap, score

root = Path(sys.argv[1]).resolve()
pins = {}
for line in Path(sys.argv[2]).read_text().splitlines():
    digest, name = line.split()
    pins[Path(name).name] = digest


def read_archive(name):
    archive = root / name
    if hashlib.sha256(archive.read_bytes()).hexdigest() != pins[name]:
        raise ValueError(name)
    return ZipFile(archive)


def reference(z):
    entry, = [n for n in z.namelist() if n.endswith('/reference.json')]
    return json.loads(z.read(entry))


with read_archive('clone-regression-c7-evidence.zip') as z:
    expanded = reference(z)

for name in sorted(pins):
    with read_archive(name) as z:
        original = reference(z)
        for key, case in expanded.items():
            g, = case['groups']
            before, = original[key]['groups']
            if (before['base'], before['fix']) != (g['base'], g['fix']):
                raise ValueError(key)
            for arm in ('baseline', 'candidate'):
                paths = [n for n in z.namelist() if f'/{key}/{arm}/' in n and n.endswith('/candidate.diff')]
                if not paths:
                    print(name, key, arm, 'no patch')
                    continue
                patch, = paths
                with tempfile.TemporaryDirectory() as tmp:
                    work = Path(tmp).resolve()
                    subprocess.run(['git', 'clone', '--quiet', '--local', '--no-checkout', root / 'ramda', work / 'ramda'], check=True)
                    subprocess.run(['git', '-C', work / 'ramda', 'checkout', '-q', g['base'], '--', 'source'], check=True)
                    subprocess.run(['git', 'apply', '--whitespace=nowarn'], input=z.read(patch), cwd=work, check=True)
                    try:
                        bits = bitmap(score(work, g), g['after'])
                    except (ValueError, subprocess.TimeoutExpired) as exc:
                        print(name, key, arm, 'execution failed', str(exc)[:80])
                        continue
                    print(name, key, arm, sum(bits), len(bits), ''.join(map(str, map(int, bits))))
