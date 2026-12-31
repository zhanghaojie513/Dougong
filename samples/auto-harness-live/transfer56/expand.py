"""Second fixed block in the same public ranking, deduplicated by upstream name."""

from corpus import *
from select56 import inspect, excluded

if __name__ == "__main__":
    prior = {n.lower() for n in json.loads((root / "origins.json").read_text())}
    block = []
    for line in (root / "frame.jsonl").read_text().splitlines():
        _, n, why = json.loads(line)
        if why == "budget" and n.lower() not in prior and not excluded.search(n):
            block.append(n)
            prior.add(n.lower())
            if len(block) == 120:
                break
    (root / "block.json").write_text(json.dumps(block))
    with cf.ThreadPoolExecutor(4) as pool, cf.ThreadPoolExecutor(3) as cpu:
        pending = [
            cpu.submit(inspect, n) for n, _ in zip(block, pool.map(clone, block))
        ]
        for job in pending:
            job.result()
