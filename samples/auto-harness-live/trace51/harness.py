import textwrap, ast, json, sys, subprocess, tempfile, tarfile, io, os, re
from pathlib import Path

home = Path(__file__).resolve().parent
root = home.parents[2] / "artifacts/transfer51"
sys.path.insert(0, str(home.parent / "business47"))
from common47 import pin, read, encode, check, candidate, digest

sys.path.pop(0)


def git(t, *args):
    return subprocess.check_output(
        ["git", "-C", root / "repos" / t["repo"].replace("/", "--"), *args]
    )


def fragment(t):
    raw = git(t, "show", t["base"] + ":" + t["path"]).decode()
    (f,) = [
        f
        for f in ast.walk(ast.parse(raw))
        if isinstance(f, ast.FunctionDef)
        and f.name == t["name"]
        and f.lineno == t.get("line", f.lineno)
        and ("line" in t or f.col_offset == 0)
    ]
    return ast.get_source_segment(raw, f), f.col_offset


def indent_prefix(t, indent):
    if not indent or "line" not in t:
        return " " * indent
    line = git(t, "show", t["base"] + ":" + t["path"]).decode().split("\n")[t["line"]-1]
    return line[:indent]


def src(t):
    segment, indent = fragment(t)
    return textwrap.dedent(indent_prefix(t, indent) + segment) if indent else segment


def run(t, patch=None, blind=False, *, origins=False, extra_tests=None, replacements=None):
    for path in [t["path"], *(t["tests"] if blind else t["suite"])]:
        check(
            not Path(path).is_absolute()
            and ".." not in Path(path).parts
            and path.endswith(".py")
            and not path.startswith("-"),
            "path",
        )
    if blind:
        check(all("test" in p and p != t["path"] for p in t["tests"]), "tests only")
        check(
            git(t, "rev-parse", t["fix"] + "^").decode().strip() == t["base"], "parent"
        )
    with tempfile.TemporaryDirectory(dir=root) as d:
        directory = Path(d).resolve()
        with tarfile.open(fileobj=io.BytesIO(git(t, "archive", t["base"]))) as tar:
            tar.extractall(
                directory,
                members=[m for m in tar if m.isfile() and m.size < 2000000],
                filter="data",
            )
        # Materialize only missing setuptools_scm version metadata in a git archive.
        config = directory / "pyproject.toml"
        if "line" in t and config.is_file():
            import tomllib

            scm = (
                tomllib.loads(config.read_text())
                .get("tool", {})
                .get("setuptools_scm", {})
            )
            target = scm.get("write_to")
            if (
                target
                and Path(target).name == "version.py"
                and ".." not in Path(target).parts
                and not Path(target).is_absolute()
            ):
                metadata = directory / target
                if metadata.parent.is_dir() and not metadata.exists():
                    metadata.write_text('version = __version__ = "0+archive"\n')
        if blind:
            for path in t["tests"]:
                file = directory / path
                file.parent.mkdir(exist_ok=True, parents=True)
                file.write_bytes(git(t, "show", t["fix"] + ":" + path))
        if patch:
            file = directory / t["path"]
            old, indent = fragment(t)
            check(
                candidate(src(t), patch) and file.read_text().count(old) == 1,
                "invalid patch",
            )
            replacement = (
                textwrap.indent(patch, indent_prefix(t, indent)).lstrip() if indent else patch
            )
            file.write_text(file.read_text().replace(old, replacement))
        if replacements is not None:
            check(not patch and 0 < len(replacements) <= 16, "edit set")
            staged = []
            for name, (original, revised) in replacements.items():
                relative = Path(name)
                check(not relative.is_absolute() and ".." not in relative.parts and
                      relative.suffix == ".py" and "test" not in name and
                      (not blind or name not in t["tests"]), "production file")
                file = directory / relative
                check(file.is_file() and file.read_bytes() == original and
                      original != revised and len(revised) <= 2000000, "snapshot drift")
                compile(revised, name, "exec")
                staged.append((file, revised))
            for file, revised in staged:
                file.write_bytes(revised)
        if extra_tests is not None:
            check(not blind and len(t["suite"]) == 1 and t["suite"][0] != t["path"], "probe suite")
            with (directory / t["suite"][0]).open("a", encoding="utf8") as stream:
                stream.write("\n\n" + extra_tests + "\n")
        (directory / "trace51.ini").write_text("[pytest]\n")
        exe = Path(sys.executable).resolve()
        worker = home / "worker.py"
        deps = root / ("expanded" if t.get("expanded") else "deps")
        dependency_dir = t.get("dependency_dir")
        if dependency_dir:
            check(re.fullmatch(r"venv/[a-f0-9]{40}", dependency_dir), "dependency directory")
        paths = [directory, exe.parent.parent, worker, deps, *([root / dependency_dir] if dependency_dir else [])]
        scratch = directory / ".scratch"
        scratch.mkdir()
        profile = (
            "(version 1)(allow default)(deny process-fork)(deny network*)(deny file-write*)(allow file-write* (subpath "
            + json.dumps(str(scratch))
            + '))(deny file-read-data (subpath "/Users")(subpath "/Volumes")(subpath "/private/var"))(allow file-read-data '
            + "".join("(subpath " + json.dumps(str(p)) + ")" for p in paths)
            + ")"
        )
        tests = t["tests"] if blind else t["suite"]
        result = subprocess.run(
            [
                "/usr/bin/sandbox-exec",
                "-p",
                profile,
                exe,
                "-ISB",
                worker,
                deps,
                t["path"],
                t["name"],
                *tests,
            ],
            cwd=d,
            env={
                "OPENBLAS_NUM_THREADS": "1",
                "OMP_NUM_THREADS": "1",
                "HOME": "/var/empty",
                "TZ": "UTC",
                "PYTHONTZPATH": "",
                "TRACE_TEST_ORIGINS": "1" if origins else "",
                "TRACE_PARTIAL": "1" if t.get("partial") else "",
                "TRACE_PLAIN": "1" if t.get("plain_assertions") else "",
                "TRACE_APPLICATION_ENTRY": t.get("application_entry", ""),
                "TRACE_APPLICATION_DEPS": str(root / dependency_dir) if dependency_dir else "",
                "TARGET_LINE": str(t.get("trace_line",0)),
                "TMPDIR": str(scratch),
                "HYPOTHESIS_STORAGE_DIRECTORY": str(scratch),
                "PYTEST_DISABLE_PLUGIN_AUTOLOAD": "1",
            },
            timeout=35,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )
        out = result.stdout.decode(errors="replace")
        if os.getenv("TRACE_DEBUG"):
            print(out[-1200:])
        r = json.loads(out.rpartition("RESULT51")[2])
        check(r["rc"] in (0, 1) and r["tests"], "test execution")
        return r
