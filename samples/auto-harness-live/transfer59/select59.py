"""Select parent snapshots before opening any later implementation or test contents."""

from pathlib import Path
import concurrent.futures
import json
import re
import subprocess
import sys
import tomllib
import shutil
import configparser
from importlib.metadata import distributions

here = Path(__file__).resolve().parent
sys.path.insert(0, str(here.parent / "transfer58"))
import extra
import screen
import apps
import study
import edit
import curate

root = here.parents[2] / "artifacts/transfer59"
previous = root.parent / "transfer58"
for module in (apps, extra, screen, study, study.harness, edit, curate, apps.corpus):
    module.root = root
study.harness.home = study.folder


def tree(task):
    paths = study.git(task, "ls-tree", "-r", "--name-only", task["base"]).decode().splitlines()
    return set(paths)


def manifest(task, paths):
    return (tomllib.loads(study.git(task, "show", task["base"] + ":pyproject.toml").decode())
            if "pyproject.toml" in paths else {})


def application(task):
    paths = tree(task)
    entry_shape = r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*"
    spec = manifest(task, paths)
    declarations = sorted(spec.get("project", {}).get("scripts", {}).items())
    declarations += sorted(spec.get("tool", {}).get("poetry", {}).get("scripts", {}).items())
    if "setup.cfg" in paths:
        config = configparser.ConfigParser(interpolation=None)
        config.read_string(study.git(task, "show", task["base"] + ":setup.cfg").decode())
        for line in config.get("options.entry_points", "console_scripts", fallback="").splitlines():
            name, sep, value = line.partition("=")
            if sep:
                declarations.append((name.strip(), value.strip()))
    for _, value in declarations:
        if isinstance(value, str) and re.fullmatch(entry_shape + ":" + entry_shape, value):
            return value
    for path in sorted(paths):
        match = re.fullmatch(r"(?:src/)?([A-Za-z_]\w*)/__main__\.py", path)
        if match and match[1] not in ("test", "tests", "examples", "docs"):
            return match[1]
    return None


def dependencies(task):
    from pip._vendor.packaging.requirements import Requirement, InvalidRequirement

    paths = tree(task)
    project = manifest(task, paths).get("project", {})
    declared = list(project.get("dependencies", []))
    for group, requirements in project.get("optional-dependencies", {}).items():
        if group in ("dev", "test", "tests", "testing"):
            declared.extend(requirements)
    if "setup.cfg" in paths:
        config = configparser.ConfigParser(interpolation=None)
        config.read_string(study.git(task, "show", task["base"] + ":setup.cfg").decode())
        declared.extend(config.get("options", "install_requires", fallback="").splitlines())
        for group in ("dev", "test", "tests", "testing"):
            declared.extend(config.get("options.extras_require", group, fallback="").splitlines())
    for path in sorted(paths.intersection({
        "requirements.txt", "requirements-dev.txt", "requirements-test.txt",
        "requirements/test.txt", "requirements/tests.txt", "requirements/dev.txt",
    })):
        declared.extend(study.git(task, "show", task["base"] + ":" + path).decode().splitlines())
    requirements = []
    for text in declared:
        try:
            requirement = Requirement(text.split(" #", 1)[0].strip())
        except InvalidRequirement:
            continue
        if requirement.url is None:
            requirements.append(str(requirement))
    return sorted(set(requirements))


def prepare(task):
    declared = dependencies(task)
    study.check(0 < len(declared) <= 64, "no supported dependency declarations")
    target = root / "venv" / task["base"]
    cache = root / "installed" / task["base"]
    cache.parent.mkdir(exist_ok=True)
    if not cache.exists():
        result = subprocess.run(
            [sys.executable, "-m", "pip", "--isolated", "install", "--only-binary=:all:",
             "--index-url", "https://pypi.org/simple", "--disable-pip-version-check",
             "--target", target, *declared],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=75, check=False)
        study.pin(cache, dict(requirements=declared, installed=result.returncode == 0), True)
    study.check(study.read(cache)["installed"], "wheel installation")
    exclude_own_release(task, target)
    task["dependency_dir"] = "venv/" + task["base"]


def exclude_own_release(task, path):
    own = manifest(task, tree(task))
    names = {
        task["repo"].rsplit("/", 1)[-1],
        own.get("project", {}).get("name"),
        own.get("tool", {}).get("poetry", {}).get("name"),
    }
    normalized = {re.sub(r"[-_.]+", "-", s.lower()) for s in names if s}
    installed = {
        re.sub(r"[-_.]+", "-", d.metadata["Name"].lower())
        for d in distributions(path=[str(path)]) if d.metadata.get("Name")
    }
    study.check(not normalized.intersection(installed), "installed own release")


def inspect(repo, recover=False):
    apps.corpus.clone(repo)
    if not (root / "repos" / repo.replace("/", "--") / ".git/HEAD").exists():
        return dict(repo=repo, reason="clone")
    failures = []
    try:
        head = dict(repo=repo, base="HEAD")
        if not application(head):
            return dict(repo=repo, reason="no entry")
        if len(study.git(head, "ls-tree", "-rl", "HEAD")) > 750_000:
            return dict(repo=repo, reason="size")
        for task, hidden in list(curate.candidates(repo))[:4]:
            try:
                entry = application(task)
                if not entry:
                    continue
                task.update(application_entry=entry, expanded=True)
                exclude_own_release(task, root / "expanded")
                try:
                    a, b = study.stable(task)
                except (ValueError, OSError, subprocess.SubprocessError):
                    if not recover:
                        raise
                    prepare(task)
                    a, b = study.stable(task)
                study.check(a["application"] and b["application"], "application startup")
                study.check({k: v[:2] for k, v in a["trace"].items()} ==
                            {k: v[:2] for k, v in b["trace"].items()}, "snapshot drift")
                study.check(all(
                    a["errors"].get(test) == "AssertionError" and a["trace"].get(test, [[]])[0]
                    for test, outcome in a["tests"].items() if outcome == "failed"
                ), "old failure outside business assertions")
                directory = study.job(task)
                study.pin(directory / "before", a, True)
                surface = edit.plan(task)
                study.check(any(study.cross(e) for e in surface["links"]), "no cross-file edit scope")
                study.check(apps.filter_scope(str(surface["slots"])), "out of scope")
                study.pin(directory / "surface", surface, True)
                return dict(repo=repo, reason="eligible", task=task, hidden=hidden)
            except (ValueError, KeyError, OSError, SyntaxError, configparser.Error, subprocess.SubprocessError) as e:
                failures.append(str(e)[:80] if type(e) is ValueError else type(e).__name__)
    except (ValueError, KeyError, OSError, SyntaxError, configparser.Error, subprocess.SubprocessError) as e:
        failures.append(type(e).__name__)
    return dict(repo=repo, reason="no eligible snapshot", failures=failures)


def seen_repositories():
    seen = {
        path.name.replace("--", "/").lower()
        for path in root.parent.glob("transfer*/repos/*")
        if path.parent.parent != root
    }
    for frame in root.glob("frame*"):
        seen.update(repo.lower() for repo in study.read(frame)["repositories"])
    return seen


def main(wave):
    for local in ("repos", "meta"):
        (root / local).mkdir(exist_ok=True, parents=True)
    if not (root / "expanded").exists():
        shutil.copytree(previous / "expanded", root / "expanded")
    seen = seen_repositories()
    existing = "\n".join(
        path.read_text(errors="replace")
        for path in (here.parents[2] / "docs/auto-harness-history").rglob("*.md")
    ).lower()
    rows = json.loads((extra.prior / "ranking.json").read_text())["rows"]
    names = [
        r["project"] for r in rows
        if re.fullmatch(r"[\w.-]+", r["project"])
        and re.search(r"cli|format|convert|report|calendar|document|render|table|pdf|markdown|config|tool$"
                      if wave == 1 else
                      r"(?:^|-)cli(?:-|$)|format|convert|calendar|document|render|table|pdf|markdown|config",
                      r["project"], re.I)
        and apps.filter_scope(r["project"])
        and (wave >= 4 or not (previous / "meta" / r["project"]).exists())
        and (wave >= 4 or not (extra.prior / "meta" / r["project"]).exists())
        and (wave == 1 or not (root / "meta" / r["project"]).exists())
    ]
    if wave >= 4:
        names = [name for name in names if (extra.prior / "meta" / name).is_file() or (previous / "meta" / name).is_file()]
    names = names[:160 if wave >= 4 else 100]

    def lookup(name):
        for source in (previous, extra.prior):
            cached = source / "meta" / name
            if cached.is_file():
                data = study.read(cached)
                return data.get("origin") if isinstance(data, dict) else data
        return extra.lookup(name)

    with concurrent.futures.ThreadPoolExecutor(10) as pool:
        candidates = []
        for repo in pool.map(lookup, names):
            if repo and apps.filter_scope(repo) and repo.lower() not in seen and repo.lower() not in existing:
                candidates.append(repo)
                seen.add(repo.lower())
    study.pin(root / ("frame" if wave == 1 else f"frame-{wave}"),
              dict(projects=names, repositories=candidates), True)
    with concurrent.futures.ThreadPoolExecutor(5) as pool:
        results = list(pool.map(inspect, candidates))
    study.pin(root / ("selection" if wave == 1 else f"selection-{wave}"), results, True)
    print(json.dumps(dict(repositories=len(results), eligible=sum("task" in r for r in results))), flush=True)


def recover(waves, destination="recovery"):
    records = {r["repo"]: r for wave in waves for r in study.read(root / wave)}
    retry = [name for name, row in records.items() if row.get("failures") and not row.get("task")]
    with concurrent.futures.ThreadPoolExecutor(5) as pool:
        results = list(pool.map(lambda repo: inspect(repo, recover=True), retry))
    study.pin(root / destination, results, True)
    print(json.dumps(dict(repositories=len(results), eligible=sum("task" in r for r in results))), flush=True)


def public_topics():
    topics = ("csv", "document-converter", "static-site-generator", "productivity")
    seen = seen_repositories()
    candidates = []
    for topic in topics:
        raw = subprocess.check_output(
            ["gh", "search", "repos", "--topic", topic, "--language", "Python", "--sort", "stars",
             "--limit", "25", "--json", "fullName,description,isArchived"],
            timeout=25)
        for row in json.loads(raw):
            name = row["fullName"]
            if (name.lower() in seen or row["isArchived"] or
                not re.fullmatch(r"[\w.-]+/[\w.-]+", name) or
                not apps.filter_scope(name + " " + (row["description"] or ""))):
                continue
            seen.add(name.lower())
            candidates.append(name)
    study.pin(root / "frame-topics", dict(topics=topics, repositories=candidates), True)
    with concurrent.futures.ThreadPoolExecutor(7) as pool:
        results = list(pool.map(inspect, candidates))
    study.pin(root / "selection-topics", results, True)
    print(json.dumps(dict(repositories=len(results), eligible=sum("task" in r for r in results))), flush=True)


if __name__ == "__main__":
    if sys.argv[1:2] == ["recover"]:
        recover(sys.argv[2:])
    elif sys.argv[1:2] == ["recover-assertions"]:
        recover(sys.argv[2:], "recovery-assertions")
    elif sys.argv[1:2] == ["recover-topics"]:
        recover(["selection-topics"], "recovery-topics")
    elif sys.argv[1:2] == ["topics"]:
        public_topics()
    else:
        main(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
