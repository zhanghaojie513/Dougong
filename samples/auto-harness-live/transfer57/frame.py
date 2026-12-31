from pathlib import Path
import sys, json, concurrent.futures as cf

folder = Path(__file__).resolve().parent
sys.path.insert(0, str(folder.parent / "transfer56"))
import corpus
from select56 import excluded

root = folder.parents[2] / "artifacts/transfer57"
prior = root.parent / "transfer56"
corpus.root = root


def fetch(n):
    corpus.clone(n)
    (root / (n.replace("/", "--") + ".fetched")).touch()


if __name__ == "__main__":
    (root / "repos").mkdir(exist_ok=True, parents=True)
    seen = {
        n.casefold()
        for f in ["origins", "block"]
        for n in json.loads((prior / (f + ".json")).read_text())
    }
    seen.update(
        p.name.replace("--", "/").casefold()
        for p in root.parent.glob("transfer*/repos/*")
        if p.parent.parent != root
    )
    names = []
    for s in (prior / "frame.jsonl").read_text().splitlines():
        _, n, why = json.loads(s)
        if why == "budget" and n.casefold() not in seen and not excluded.search(n):
            names.append(n)
            seen.add(n.casefold())
            if len(names) == 180:
                break
    (root / "names.json").write_text(json.dumps(names))
    with cf.ThreadPoolExecutor(7) as pool:
        list(pool.map(fetch, names))
