from apps import *
from screen import screen
import urllib.request as http


def lookup(name):
    f = root / "meta" / name
    if f.exists():
        return json.loads(f.read_text())
    n = None
    try:
        with http.urlopen("https://pypi.org/pypi/" + name + "/json", timeout=10) as r:
            data = json.load(r)
        info = data["info"]
        summary = info["summary"] or ""
        if any(
            u["filename"].endswith("none-any.whl") and u["size"] < 1500000
            for u in data["urls"]
        ) and filter_scope(summary):
            for url in (info["project_urls"] or {}).values():
                m = re.match(r"https?://github.com/([\w.-]+/[\w.-]+)", url)
                if m and filter_scope(m[1]):
                    n = m[1].removesuffix(".git")
                    break
    except Exception:
        pass
    f.write_text(json.dumps(n))
    return n


if __name__ == "__main__":
    rank = json.loads((prior / "ranking.json").read_text())["rows"]
    pattern = r"cli$|^cli-|formatter|convert|tool$|book|invoice|budget|ledger|report|markdown|document|calendar|mail|note|blog|organize|journal|resume|account|expense|subtitle|recipe|weather|translat|task|todo|render|diagram|table|localiz|publish|lint|format|ticket|photo|catalog|template|tracker|schedule|editor|music|video|dashboard|finance|pricing|label|shopping|print|preview|readme|writer|docx|docs|changelog|presentation|plot|slides|profil|readthedocs|mkdocs|route|convert|packag|feed|visual|extract|notebook|timesheet|manifest|search|checker|planner|typecheck|sort|config|clean|calc"
    names = [
        r["project"]
        for r in rank
        if re.fullmatch(r"[\w.-]+", r["project"])
        and re.search(pattern, r["project"])
        and not re.search(corpus.omit, r["project"], re.I)
        and filter_scope(r["project"])
        and not (prior / "meta" / r["project"]).exists()
    ]
    seen = {
        p.name.replace("--", "/").lower()
        for p in root.parent.glob("transfer*/repos/*")
        if p.parent.parent != root
    }
    seen.update(n.lower() for n in json.loads((root / "names.json").read_text()))
    old = " ".join(
        p.read_text(errors="ignore")
        for f in (folder.parents[2] / "docs/auto-harness-history", folder.parent)
        for p in f.rglob("*")
        if p.suffix in (".md", ".json", ".py")
        and folder not in p.parents
        and p.stat().st_size < 5000000
    ).lower()

    def run_one(n):
        fetch(n)
        screen(n)

    selected = []
    with cf.ThreadPoolExecutor(10) as meta, cf.ThreadPoolExecutor(7) as pool:
        futures = []
        for n in meta.map(lookup, names):
            if n and n.lower() not in seen and n.lower() not in old:
                selected.append(n)
                seen.add(n.lower())
                futures.append(pool.submit(run_one, n))
                if len(selected) >= 180:
                    break
        (root / "extra.json").write_text(json.dumps(selected))
        for f in futures:
            f.result()
