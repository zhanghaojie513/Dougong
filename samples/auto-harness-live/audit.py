"""Recompute manifests from original bytes independently of the .NET inspector. No model calls."""
import base64
import hashlib
import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import zipfile

if not __debug__:
    raise RuntimeError("Assertions required")
root = Path(__file__).resolve().parents[2] / "artifacts" / "auto-harness-sdk"
batch = sys.argv[1]
assert batch in {"release-v1", "api-v1"}
run = root / batch

def load(file):
    return json.loads(file.read_bytes())

def digest(data):
    return hashlib.sha256(data).hexdigest().upper()

def manifest(target, expected):
    if batch == "api-v1":
        name = "Dougong." + target
        path = run / "inputs" / (name.rsplit(".", 1)[0] + ".xml")
        raw = path.read_bytes()
        entries = []
        # XDocument.Load ignores whitespace-only nodes between sibling elements.
        for m in ET.fromstring(raw).findall("members/member"):
            key = m.attrib["name"]
            if key.startswith(("M:"+name+".", "P:"+name+".")):
                entries.append(dict(signature=key, documentation=" ".join("".join(t for t in m.itertext() if t.strip()).split())))
        result = dict(type=name, entries=entries)
    else:
        path = (run / "inputs" if (run / "inputs").exists() else root.parent / "final") / expected["package"]
        raw = path.read_bytes()
        with zipfile.ZipFile(path) as archive:
            entries = [dict(path=p, bytes=archive.getinfo(p).file_size, sha256=digest(archive.read(p)))
                       for p in sorted(archive.namelist())]
        result = dict(package=path.name, entries=entries)
    result["sha512"] = base64.b64encode(hashlib.sha512(raw).digest()).decode()
    assert result == expected
    return result

plan = load(run / "plan.json")
result = load(run / "result.json")
journal = load(run / "isolated" / "runs" / result["Evaluation"]["RunId"] / "journal.json")
assert journal["stage"] == "finished" and journal["result"]["outcome"] == result["Evaluation"]["Outcome"]
g = journal["plan"]["gates"]
assert (g["minimumDevelopmentQualityGain"],g["maximumDurationRatio"],g["maximumTokenRatio"]) == (.05,1.5,1.25)
expected = {k:manifest(k,v) for k,v in plan["inputs"].items()}
dev = {t["id"] for t in journal["plan"]["developmentTasks"]}
val = {t["id"] for t in journal["plan"]["validationTasks"]}
assert dev.isdisjoint(val) and dev | val == set(expected)
original = plan["original"]["ContentHash"]
arms = {"baseline":{}, "candidate":{}}
development_evidence = set()
for trial in journal["trials"]:
    name = trial["taskId"]
    item = load(run / "trials" / trial["id"] / "report.json")
    arm = "baseline" if item["Version"]["ContentHash"] == original else "candidate"
    assert item["Version"]["ContentHash"] == trial["version"]["contentHash"]
    assert name not in arms[arm] and item["Id"] == name
    trace = item["run"]["Trace"]
    calls = trace["Calls"]
    direct = trace["ProjectedTool"]
    if direct:
        assert len(calls)==1 and calls[0]["ToolId"] == direct and calls[0]["ContentHash"] == trace["OutputHash"]
    assert digest(item["run"]["Output"].encode()) == trace["OutputHash"]
    try:
        output = json.loads(item["run"]["Output"])
    except ValueError:
        output = None
    checks = {c["Name"]:c["Passed"] for c in item["checks"]}
    assert checks["integrity"] == (expected[name] == output) and checks["json"] == isinstance(output,dict)
    assert checks["source"] == (len(calls)==1 and calls[0]["Outcome"]==0)
    ev = trial["result"]
    assert ev["passed"] == all(checks.values()) and ev["completed"]
    metrics = ev["metrics"]
    assert metrics["usage"]["tokens"] == sum(item["Bills"]) and len(item["Bills"]) == trace["Requests"] <= 12
    assert metrics["elapsedSeconds"] <= 420
    if arm=="baseline" and name in dev and not ev["passed"]:
        development_evidence.add(ev["evidenceId"])
    arms[arm][name] = dict(passed=ev["passed"],tokens=sum(item["Bills"]),seconds=metrics["elapsedSeconds"],
                           calls=trace["Requests"],checks=checks,direct=direct)
for step in result["Planning"]:
    assert set(step["EvidenceIds"]) <= development_evidence
    assert all(set(f["TaskIds"]) <= dev for f in step["Findings"])
tokens = sum(t["tokens"] for a in arms.values() for t in a.values()) + sum(s["Usage"]["Tokens"] for s in result["Planning"])
assert tokens == journal["tokens"] == result["Evaluation"]["KnownTokens"] <= 3_000_000

def compare(ids,minimum):
    def total(side,key):
        return sum(arms[side][n][key] for n in ids)
    gain=(total("candidate","passed")-total("baseline","passed"))/len(ids)
    ratios={k:total("candidate",k)/total("baseline",k) for k in ("seconds","tokens")}
    lost=[(n,k) for n in ids for k,v in arms["baseline"][n]["checks"].items() if v and not arms["candidate"][n]["checks"][k]]
    return dict(gain=gain,ratios=ratios,lost=lost,passed=not lost and gain>=minimum and ratios["seconds"]<=1.5 and ratios["tokens"]<=1.25)

groups={}
if dev <= set(arms["candidate"]):
    groups["dev"]=compare(dev,.05)
    if groups["dev"]["passed"]:
        groups["validation"]=compare(val,0)
active=load(next((run/"isolated"/"active").glob("*.json")))
promoted=groups.get("validation",{}).get("passed",False)
if promoted:
    package=Path(result["Package"])
    assert digest(package.read_bytes())==result["PackageHash"]
    with zipfile.ZipFile(package) as z:
        assert digest(z.read("bundle.json"))==active["version"]["contentHash"]==result["Evaluation"]["Candidate"]["ContentHash"]
    assert active["revision"]==2 and result["Activation"]["Revision"]==2
else:
    assert active["revision"]==1 and not result["Package"] and not result["Activation"]
print(json.dumps(dict(arms=arms,groups=groups,tokens=tokens,promoted=promoted),indent=2))
