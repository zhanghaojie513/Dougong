from frame import *
from curate import screen

if __name__ == "__main__":
    seen = {
        s.casefold()
        for p in (prior / "origins.json", prior / "block.json", root / "names.json")
        for s in json.loads(p.read_text())
    }
    seen.update(
        p.name.replace("--", "/").casefold()
        for p in root.parent.glob("transfer*/repos/*")
        if p.parent.parent != root
    )
    block = []
    for line in (prior / "frame.jsonl").read_text().splitlines():
        _, n, status = json.loads(line)
        if status == "budget" and not excluded.search(n) and n.casefold() not in seen:
            block.append(n)
            seen.add(n.casefold())
            if len(block) == 120:
                break
    (root / "second.json").write_text(json.dumps(block))
    with cf.ThreadPoolExecutor(5) as network, cf.ThreadPoolExecutor(3) as cpu:
        pending = []
        tasks = {network.submit(fetch, n): n for n in block}
        for result in cf.as_completed(tasks):
            result.result()
            pending.append(cpu.submit(screen, tasks[result]))
        for f in pending:
            f.result()
