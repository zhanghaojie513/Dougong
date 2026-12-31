from generate import *

if __name__ == "__main__":
    arm = sys.argv[1]
    check(arm in modes[:2], "arm")
    for t in read(folder / "tasks.json"):
        evaluate(t, arm, arm)
