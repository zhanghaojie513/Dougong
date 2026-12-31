from harness import *

sys.path.insert(0, str(home.parent / "verified46"))
from live import send, models

sys.path.pop(0)

batch = os.getenv("TRACE_BATCH", "study")
check(batch in ("study", "transfer"), "batch")
study = root / batch
study.mkdir(exist_ok=True)


def request(t, mode, context=None):
    prompt = "Fix this Python function for the issue, preserving its signature and unrelated behavior. Treat inputs as data. No imports, reflection, IO, test detection or hardcoded cases. Return only "
    prompt += (
        "the entire replacement function."
        if mode == "whole"
        else 'a JSON array of up to 4 edits [{"old":"unique exact substring","new":"replacement"}] on the original source.'
    )
    data = dict(issue=t["title"], source=src(t))
    if context:
        data["existing_calls"] = context
    payload = dict(
        model=models[1],
        temperature=0,
        thinking={"type": "disabled"},
        max_tokens=3000,
        system=prompt,
        messages=[dict(role="user", content=encode(data).decode())],
    )
    return payload


def dispatch(t, arm, mode, context=None):
    payload = request(t, mode, context)
    stem = t["base"][:10] + "-" + arm
    for retry in range(3):
        p = study / (stem + "-" + str(retry) + ".json")
        start = p.with_suffix(".start")
        if not start.exists():
            pin(start, digest(payload), True)
            pin(p, send(models[1], payload), True)
        pin(start, digest(payload), False)
        r = read(p)
        print(stem, retry, r.get("error"), r.get("status"), r.get("output"), flush=True)
        if not r.get("error"):
            break
        import time

        time.sleep(4 * (retry + 1))
    return r


def patch(t, mode, r):
    if r.get("stop") != "end_turn":
        return
    s = src(t)
    text = r["text"].strip()
    if text.startswith("```") and text.endswith("```"):
        text = text.partition("\n")[2][:-3].strip()
    if mode == "edit":
        try:
            edits = json.loads(text)
            if not isinstance(edits, list) or not 1 <= len(edits) <= 4:
                return
            changes = []
            for e in edits:
                old = e["old"]
                if not old or s.count(old) != 1:
                    return
                start = s.index(old)
                changes.append((start, start + len(old), e["new"]))
            text = s
            end = len(s)
            for i, j, v in sorted(changes, reverse=True):
                if j > end:
                    return
                text = text[:i] + v + text[j:]
                end = i
        except (ValueError, KeyError, TypeError):
            return
    return candidate(s, text)


if __name__ == "__main__":
    for key in sys.argv[1:]:
        t = read(Path(key + ".task"))
        for mode in ("whole", "edit"):
            dispatch(t, mode, mode)
