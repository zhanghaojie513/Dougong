from pathlib import Path
import sys

folder = Path(__file__).resolve().parent
sys.path.insert(0, str(folder.parent / "evidence53"))
import mine as curator

curator.root = curator.harness.root = folder.parents[2] / "artifacts/transfer54"
from mine import *
from discover import rank


def collect(p):
    if not p.with_suffix(".pool").exists() and not (root / (p.name + ".pool")).exists():
        try:
            curator.mine(p)
        except subprocess.CalledProcessError:
            return
    for row in read(root / (p.name + ".pool")):
        t = {k: v for k, v in row.items() if k not in ("tests", "fix")}
        if re.search(
            "backtrack|denial|overflow|malicious|redos|hang|crash|dos attack",
            t["title"],
            re.I,
        ):
            continue
        match = discover(t, limit=2)
        if match:
            pin(root / (p.name + ".ready"), dict(row, suite=[match["path"]]), True)
            print("READY", t["repo"], t["name"], t["title"], match, flush=True)
            break


if __name__ == "__main__":
    with cf.ThreadPoolExecutor(4) as pool:
        list(
            pool.map(
                collect,
                [
                    p
                    for p in sorted((root / "repos").iterdir())
                    if (p / ".git/HEAD").exists()
                    and not (root / (p.name + ".ready")).exists()
                ],
            )
        )
