"""
Grades one benchmark investigation against its answer, by the rules in docs/benchmark.md:

- A commit answer counts when a code_change or other_change hypothesis names that commit.
- An outside answer counts when a hypothesis is of kind outside_repository.
- A deployment answer counts when a hypothesis is of kind deployment, or names the commit the release shipped.

"First" means the top-ranked hypothesis counts; "top 3" means the second or third does; otherwise, or when the
investigation did not complete, the result is "missed". Only the first three hypotheses are looked at.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any

FIRST, TOP3, MISSED = "first", "top 3", "missed"
COMMIT_KINDS = ("code_change", "other_change")
SHORT_SHA = 10  # hypotheses name a commit as "Commit <first 10 characters of the sha>"


@dataclass(frozen=True)
class Answer:
    kind: str  # commit | outside_repository | deployment
    sha: str | None  # the answer commit, or the commit the release shipped; None for outside_repository


@dataclass(frozen=True)
class Grade:
    result: str
    rank: int | None  # 1-based position of the hypothesis that counted


def names_commit(hypothesis: dict[str, Any], sha: str | None) -> bool:
    if not sha:
        return False
    return sha[:SHORT_SHA].lower() in str(hypothesis.get("explanation") or "").lower()


def counts(hypothesis: dict[str, Any], answer: Answer) -> bool:
    kind = hypothesis.get("kind")
    if answer.kind == "commit":
        return kind in COMMIT_KINDS and names_commit(hypothesis, answer.sha)
    if answer.kind == "outside_repository":
        return kind == "outside_repository"
    if answer.kind == "deployment":
        return kind == "deployment" or names_commit(hypothesis, answer.sha)
    raise ValueError(f"Unknown answer kind {answer.kind!r}.")


def grade(hypotheses: list[dict[str, Any]], answer: Answer, completed: bool) -> Grade:
    if not completed:
        return Grade(MISSED, None)
    ranked = sorted(hypotheses, key=lambda h: h.get("rank", 0))
    for position, hypothesis in enumerate(ranked[:3], start=1):
        if counts(hypothesis, answer):
            return Grade(FIRST if position == 1 else TOP3, position)
    return Grade(MISSED, None)
