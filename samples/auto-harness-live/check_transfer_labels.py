"""Build an offline retrieval probe. Only training experience is read from the batch."""
from pathlib import Path
import json, subprocess, sys

here = Path(__file__).resolve().parent
labels = json.loads((here.parents[1]/'tests/Dougong.Evolution.Tests/TransferLabels.json').read_bytes())
batch = Path(sys.argv[1]).resolve()
history = json.loads((batch/'batch.json').read_bytes())['Experience']
training = {g['fix']:g['repo'] for g in json.loads((batch/'training.json').read_bytes())}
seen = set()
for row in labels:
    key = row['Repository'], row['Name']
    if key in seen or any(training[c] == row['Repository'] for c in [row['Lesson'],*row['EquivalentWitnesses']]):
        raise ValueError(key)
    seen.add(key)
    lines = subprocess.check_output(['git','-C',batch.parent/row['Repository'],'show',
        row['Revision']+':'+row['File']],text=True).splitlines()
    index = row['Line']-1
    if row['Assertion'] not in lines[index] or row['Outcome'] not in '\n'.join(lines[index:index+2]):
        raise ValueError(key)
texts = [row['Issue'] for row in labels]+[h['Summary'] for h in history]
vectors = json.loads(subprocess.check_output(['swift',here/'upstream/embed.swift'],input=json.dumps(texts).encode()))
out = dict(History=history,Model=vectors['Model'],Vectors=dict(zip(texts,vectors['Vectors'],strict=True)))
with Path(sys.argv[2]).open('x') as f:
    json.dump(out,f)
print('Verified upstream assertions:',len(seen),'lessons:',len(history),vectors['Model'])
