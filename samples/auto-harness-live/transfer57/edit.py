"""Build an edit surface from the old dynamic call graph. Apply all spans against original bytes."""

from study import *
from functools import lru_cache


@lru_cache(maxsize=96)
def source(repo, base, path):
    check(production(path), "production")
    return git(dict(repo=repo), "show", base + ":" + path).decode()


def definitions(t, r):
    counts, edges = graph(r)
    funcs = {}
    for path in sorted(
        {k.split(":")[0] for k in counts if production(k.split(":")[0])}
    ):
        try:
            raw = source(t["repo"], t["base"], path)
            tree = ast.parse(raw)
        except (ValueError, subprocess.SubprocessError, SyntaxError):
            continue
        for parent in [tree, *[c for c in tree.body if isinstance(c, ast.ClassDef)]]:
            for f in parent.body:
                if not isinstance(f, ast.FunctionDef):
                    continue
                key = (
                    path
                    + ":"
                    + (parent.name + "." if isinstance(parent, ast.ClassDef) else "")
                    + f.name
                )
                if key not in counts:
                    continue
                text = ast.get_source_segment(raw, f)
                if len(text) > 4200 or excluded.search(text):
                    continue
                start = (
                    sum(len(l) for l in raw.splitlines(True)[: f.lineno - 1])
                    + f.col_offset
                )
                if raw[start : start + len(text)] != text:
                    continue
                if key in funcs:
                    funcs[key] = None
                else:
                    funcs[key] = dict(key=key, start=start, text=text)
    return {k: v for k, v in funcs.items() if v}


def plan(t):
    r = read(job(t) / "before")
    counts, links = graph(r)
    defs = definitions(t, r)
    links = {e: w for e, w in links.items() if all(k in defs for k in e)}
    check(defs, "empty edit surface")
    issue = words(t["title"])

    def score(k):
        return (
            4 * len(words(k) & issue) + len(issue & words(defs[k]["text"])),
            counts[k],
            k,
        )

    first = max(defs, key=score)
    edges = sorted(
        [e for e in links if cross(e)],
        key=lambda e: (first in e, sum(score(k)[0] for k in e), links[e], e),
        reverse=True,
    )
    order = [first]
    if edges:
        order.extend(edges[0])
    for e in sorted(links, key=lambda e: (first in e, links[e], e), reverse=True):
        if set(order) & set(e):
            order.extend(e)
        if len(order) > 60:
            break
    order += sorted(defs, key=score, reverse=True)
    slots = []
    for k in dict.fromkeys(order):
        if (
            len(slots) < 7
            and sum(len(s["text"]) for s in slots) + len(defs[k]["text"]) <= 7600
        ):
            slots.append(defs[k])
    chosen = {s["key"] for s in slots}
    return dict(
        slots=slots,
        links=[e for e in sorted(links) if set(e) <= chosen],
        edges=edges[:4],
    )


def modified(t, slots, edits, validator=candidate):
    check(type(edits) == list and 1 <= len(edits) <= 8, "edits")
    changes = collections.defaultdict(list)
    for e in edits:
        check(type(e) == dict and set(e) == {"id", "old", "new"}, "schema")
        i = e["id"]
        old = e["old"]
        new = e["new"]
        check(
            type(i) == int
            and 0 <= i < len(slots)
            and type(old) == type(new) == str
            and old
            and old != new
            and len(new) < 5000,
            "span",
        )
        s = slots[i]
        check(s["text"].count(old) == 1, "ambiguous")
        start = s["text"].index(old)
        changes[i].append((start, start + len(old), new))
    grouped = collections.defaultdict(list)
    for i, spans in changes.items():
        s = slots[i]
        text = s["text"]
        end = len(text)
        for start, stop, replacement in sorted(spans, reverse=True):
            check(stop <= end, "overlap")
            text = text[:start] + replacement + text[stop:]
            end = start
        check(validator(s["text"], text), "invalid function")
        path = s["key"].split(":")[0]
        grouped[path].append((s["start"], s["text"], text))
    files = {}
    for path, changeset in grouped.items():
        raw = source(t["repo"], t["base"], path)
        changed = raw
        end = len(raw)
        for start, old, new in sorted(changeset, reverse=True):
            check(
                start + len(old) <= end and raw[start : start + len(old)] == old,
                "stale",
            )
            changed = changed[:start] + new + changed[start + len(old) :]
            end = start
        compile(changed, path, "exec")
        files[path] = (raw.encode(), changed.encode())
    return files


def try_patch(t, slots, response, validator=candidate):
    if response.get("stop") != "end_turn":
        return None
    try:
        text = response["text"].strip()
        if text.startswith("```") and text.endswith("```"):
            text = text.partition("\n")[2][:-3].strip()
        edits = json.loads(text)
        return modified(t, slots, edits, validator), sorted(
            {slots[e["id"]]["key"] for e in edits}
        )
    except (SyntaxError, ValueError, KeyError, TypeError, RecursionError, IndexError):
        return None


def execute(t, files=None, blind=False, origins=False):
    a, b = [run(t, blind=blind, replacements=files, origins=origins) for _ in range(2)]
    check(
        a["tests"] == b["tests"]
        and a["errors"] == b["errors"]
        and graph(a) == graph(b),
        "drift",
    )
    return a
