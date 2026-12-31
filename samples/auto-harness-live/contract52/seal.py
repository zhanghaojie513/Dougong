from review import *


def snapshot():
    return {p.name: digest(read(p)) for p in study.iterdir() if p.name != "seal"}


def verify():
    for t in tasks:
        k = t["base"][:12]
        check((study / (k + ".assessment")).exists(), "incomplete")
        for arm in ["adaptive", *modes]:
            check((study / (k + arm + ".result")).exists(), "missing candidate")
    pin(study / "seal", snapshot(), False)


if __name__ == "__main__":
    loop(False, True)
    loop(False, False)
    review(False)
    pin(study / "seal", snapshot(), True)
    verify()
