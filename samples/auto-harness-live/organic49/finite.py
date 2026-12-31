"""Bounded search over host supplied alternatives, independent of task vocabulary."""

from itertools import islice


def unique_verified(candidates, verify, limit):
    """Abstain on ambiguity, exhaustion of budget or lack of a witness."""
    if limit < 1:
        raise ValueError("budget")
    witness = None
    for index, value in enumerate(islice(candidates, limit + 1)):
        if index == limit:
            return None
        if verify(value):
            if witness is not None and witness != value:
                return None
            witness = value
    return witness
