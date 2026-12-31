"""A repository fixture exercising the actual Python capture and .NET replay bridge."""

import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from audit59 import audit, candidate
from select59 import edit, root, study


class ExecutableFixture(unittest.TestCase):
    def test_one_layer_fix_fails_and_both_layers_pass(self):
        root.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="fixture-", dir=root) as d:
            work = Path(d)
            repo = work / "repos/local--fixture"
            repo.mkdir(parents=True)
            if (root / "expanded").is_dir():
                shutil.copytree(root / "expanded", work / "expanded", copy_function=os.link)
            else:
                subprocess.run([sys.executable, "-m", "pip", "--isolated", "install", "--only-binary=:all:",
                                "--target", work / "expanded", "pytest==9.2.0"], check=True, timeout=60)
            entry = (b"from cells import format_value\n\ndef render(x):\n    raw = format_value(x)\n"
                     b"    return x if raw >= 10 else raw\n\ndef main():\n    return 0\n")
            cells = b"def format_value(x):\n    return x if x >= 3 else x * 2\n"
            (repo / "entry.py").write_bytes(entry)
            (repo / "cells.py").write_bytes(cells)
            (repo / "examples.py").write_text("def expected_value(x):\n    return x + x\n")
            (repo / "test_business.py").write_text(
                "import pytest\n"
                "from entry import render\n"
                "from examples import expected_value\n"
                "@pytest.mark.parametrize('value', [1, 2, 3, 4])\n"
                "def test_business(value):\n"
                "    if value > 2:\n"
                "        pytest.xfail('known mismatch')\n"
                "    assert render(value) == expected_value(value)\n"
            )

            def git(*args):
                return subprocess.check_output(["git", "-C", repo, *args]).decode().strip()

            git("init", "-q")
            git("add", ".")
            git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture")
            task = dict(repo="local/fixture", base=git("rev-parse", "HEAD"), title="Entry render output",
                        suite=[], path="snapshot.py", name="snapshot", line=1, expanded=True,
                        application_entry="entry:main")
            with patch.object(study, "root", work), patch.object(study.harness, "root", work), patch.object(edit, "root", work):
                directory = study.job(task)
                study.pin(directory / "before", study.run(task), True)
                study.pin(directory / "surface", edit.plan(task), True)
                audit(task)
                capture = study.read(directory / "audit")
                self.assertEqual(4, sum(bool(row.get("Witness")) for row in capture["Original"]))
                self.assertEqual(1, len(capture["Controls"]))
                one = {"entry.py": (entry, entry.replace(b"return x if raw >= 10 else raw",
                                                         b"return (raw - 10) * 2 if raw >= 10 else 2 * x if x == 4 else raw"))}
                both = dict(one, **{"cells.py": (cells, cells.replace(b"return x if x >= 3 else x * 2",
                                                                     b"return x + 10 if x == 3 else x if x >= 3 else x * 2"))})
                receipt = dict(response="fixture", input=10, output=10)
                candidate(task, one, ["entry.py:render"], receipt, "single")
                candidate(task, both, ["entry.py:render", "cells.py:format_value"], receipt, "graph")
                study.pin(work / "cohort", [task], True)
            exe = Path(__file__).resolve().parents[1] / "bin/Release/net11.0/auto-harness-live"
            partial = json.loads(subprocess.check_output([exe, "transfer59", "single", work]))[0]
            complete = json.loads(subprocess.check_output([exe, "transfer59", "graph", work]))[0]
            self.assertEqual("unresolved", partial["Feedback"])
            self.assertEqual("reproduced-repair", complete["Feedback"])
            self.assertTrue(complete["Passed"])


if __name__ == "__main__":
    unittest.main()
