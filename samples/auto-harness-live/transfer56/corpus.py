"""Fixed corpus frame. Input is the 30-day public PyPI download ranking, not a hand-picked list."""

from pathlib import Path
import json, re, sys, subprocess, concurrent.futures as cf

here = Path(__file__).resolve().parent
repo = here.parents[2]
root = repo / "artifacts/transfer56"
scope = r"csv|excel|xlsx|sheet|invoice|phone|postal|address|email|mail|currenc|money|finance|price|tax|account|calendar|holiday|date|time|duration|schedule|cron|country|countries|language|locale|text|word|spell|slug|markdown|html|xml|yaml|toml|document|pdf|book|unit|measure|number|numeric|decimal|table|geo|map|chart|plot|color|image|photo|metadata|template|format|schema|validat|parser|timezone|human|report|translat|barcode|inventory|payment|order|trade|retail|shipping|ticket|store|shop|weather|event|music|recipe|food|sport|travel|flight|stock|address|contact|customer|product|metric|label|graph"
omit = r"crypto|hash|secur|ssl|auth|password|jwt|token|cipher|attack|vuln|exploit|azure|google|amazon|aws|boto|cloud|sdk|client|api-|plugin|pytest|types-|sphinx|mypy|lint|gcp|django-|flask-|grpc|apache-|protobuf|proto-|openai|langchain|robotframework|pandas-|pyspark"


def metadata(n):
    f = root / "meta" / n
    if not f.exists():
        try:
            raw = subprocess.check_output(
                [
                    "curl",
                    "-fsSL",
                    "--max-time",
                    "14",
                    "--max-filesize",
                    "4000000",
                    "https://pypi.org/pypi/" + n + "/json",
                ],
                stderr=subprocess.DEVNULL,
            )
            d = json.loads(raw)
            urls = [
                u
                for u in d["urls"]
                if u["filename"].endswith("none-any.whl") and u["size"] < 1100000
            ]
            info = d["info"]
            origins = []
            for u in (info.get("project_urls") or {}).values():
                m = re.match(r"https?://github.com/([\w.-]+/[\w.-]+)", u)
                if m:
                    origins.append(m[1].removesuffix(".git"))
            f.write_text(
                json.dumps(dict(origin=origins[0] if origins and urls else None))
            )
        except Exception:
            f.write_text("{}")
    return json.loads(f.read_text()).get("origin")


def clone(n):
    path = root / "repos" / n.replace("/", "--")
    if path.exists():
        return
    try:
        subprocess.run(
            [
                "git",
                "-c",
                "http.version=HTTP/1.1",
                "clone",
                "-q",
                "--no-checkout",
                "--single-branch",
                "--depth=400",
                "https://github.com/" + n + ".git",
                path,
            ],
            timeout=80,
            check=True,
            stderr=subprocess.DEVNULL,
        )
        print(n, flush=True)
    except subprocess.SubprocessError:
        print("failed", n, flush=True)


def main():
    (root / "repos").mkdir(parents=True, exist_ok=True)
    if (root / "frame.jsonl").exists():
        raise FileExistsError("Use a clean study directory for a new sampling frame.")
    (root / "meta").mkdir(exist_ok=True)
    rank = json.loads((root / "ranking.json").read_text())["rows"]
    prior = {
        p.name.replace("--", "/").lower()
        for p in root.parent.glob("transfer*/repos/*")
        if p.parent.parent != root
    }
    old = " ".join(
        p.read_text(errors="ignore")
        for folder in (repo / "docs/auto-harness-history", here.parent)
        for p in folder.rglob("*")
        if p.suffix in (".md", ".json", ".py") and p.stat().st_size < 5000000
    ).lower()
    names = [
        r["project"]
        for r in rank
        if re.fullmatch("[a-zA-Z0-9_.-]+", r["project"])
        and re.search(scope, r["project"], re.I)
        and not re.search(omit, r["project"], re.I)
    ]
    selected = []
    with cf.ThreadPoolExecutor(10) as pool, cf.ThreadPoolExecutor(5) as gitpool:
        for name, n in zip(names, pool.map(metadata, names)):
            reason = "unavailable"
            if n:
                reason = (
                    "previous" if n.lower() in prior or n.lower() in old else "included"
                )
                if reason == "included" and len(selected) >= 120:
                    reason = "budget"
                if reason == "included":
                    selected.append(n)
                    prior.add(n.lower())
                    gitpool.submit(clone, n)
            with (root / "frame.jsonl").open("a") as w:
                w.write(json.dumps([name, n, reason]) + "\n")
    (root / "origins.json").write_text(json.dumps(selected))


if __name__ == "__main__":
    main()
