"""
Grades one benchmark investigation against its answer, by the rules in docs/benchmark.md:

- A commit answer counts when a code_change or other_change hypothesis names that commit.
- An outside answer counts when an outside_repository hypothesis names the outside cause: one of the scenario's
  cause terms (the failing system or its error) appears in its explanation.
- A deployment answer counts when a hypothesis of any kind names the commit the release shipped.

A hypothesis that says only "the cause is outside the repository" or "a deployment changed something" names nothing
and does not count.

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
    cause_terms: tuple[str, ...] = ()  # outside_repository only: names of the failing system or its error


@dataclass(frozen=True)
class Grade:
    result: str
    rank: int | None  # 1-based position of the hypothesis that counted


def names_commit(hypothesis: dict[str, Any], sha: str | None) -> bool:
    if not sha:
        return False
    return sha[:SHORT_SHA].lower() in str(hypothesis.get("explanation") or "").lower()


def names_cause(hypothesis: dict[str, Any], terms: tuple[str, ...]) -> bool:
    explanation = str(hypothesis.get("explanation") or "").lower()
    return any(term.lower() in explanation for term in terms)


def counts(hypothesis: dict[str, Any], answer: Answer) -> bool:
    kind = hypothesis.get("kind")
    if answer.kind == "commit":
        return kind in COMMIT_KINDS and names_commit(hypothesis, answer.sha)
    if answer.kind == "outside_repository":
        if not answer.cause_terms:
            raise ValueError("An outside_repository answer needs cause terms.")
        return kind == "outside_repository" and names_cause(hypothesis, answer.cause_terms)
    if answer.kind == "deployment":
        return names_commit(hypothesis, answer.sha)
    raise ValueError(f"Unknown answer kind {answer.kind!r}.")


def grade(hypotheses: list[dict[str, Any]], answer: Answer, completed: bool) -> Grade:
    if not completed:
        return Grade(MISSED, None)
    ranked = sorted(hypotheses, key=lambda h: h.get("rank", 0))
    for position, hypothesis in enumerate(ranked[:3], start=1):
        if counts(hypothesis, answer):
            return Grade(FIRST if position == 1 else TOP3, position)
    return Grade(MISSED, None)
