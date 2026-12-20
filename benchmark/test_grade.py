"""Tests for the benchmark grader. Run: python -m unittest discover -s benchmark -p "test_*.py"."""

from __future__ import annotations

import unittest

from grade import FIRST, MISSED, TOP3, Answer, grade

SHA = "a16d42b9c0ffee0123456789abcdef0123456789"


def hyp(rank: int, kind: str, explanation: str = "") -> dict[str, object]:
    return {"rank": rank, "kind": kind, "explanation": explanation}


NAMED = f"Commit {SHA[:10]} changed PriceCalculator.Total."
OTHER = "Commit 0000000000 changed the README."


class GradeTests(unittest.TestCase):
    def test_commit_answer_first_when_the_top_code_change_names_the_commit(self) -> None:
        g = grade([hyp(1, "code_change", NAMED), hyp(2, "code_change", OTHER)], Answer("commit", SHA), True)
        self.assertEqual((FIRST, 1), (g.result, g.rank))

    def test_commit_answer_top3_when_ranked_second_or_third(self) -> None:
        g = grade([hyp(1, "code_change", OTHER), hyp(2, "other_change", OTHER), hyp(3, "other_change", NAMED)],
                  Answer("commit", SHA), True)
        self.assertEqual((TOP3, 3), (g.result, g.rank))

    def test_commit_answer_missed_when_only_fourth(self) -> None:
        hs = [hyp(i, "code_change", OTHER) for i in (1, 2, 3)] + [hyp(4, "code_change", NAMED)]
        self.assertEqual(MISSED, grade(hs, Answer("commit", SHA), True).result)

    def test_commit_answer_needs_a_change_kind(self) -> None:
        g = grade([hyp(1, "deployment", NAMED)], Answer("commit", SHA), True)
        self.assertEqual(MISSED, g.result)

    def test_hypotheses_are_read_in_rank_order(self) -> None:
        g = grade([hyp(2, "code_change", NAMED), hyp(1, "code_change", OTHER)], Answer("commit", SHA), True)
        self.assertEqual((TOP3, 2), (g.result, g.rank))

    def test_outside_answer_needs_outside_repository_kind(self) -> None:
        answer = Answer("outside_repository", None)
        self.assertEqual(FIRST, grade([hyp(1, "outside_repository")], answer, True).result)
        self.assertEqual(MISSED, grade([hyp(1, "code_change", NAMED)], answer, True).result)

    def test_deployment_answer_counts_a_deployment_or_the_shipped_commit(self) -> None:
        answer = Answer("deployment", SHA)
        self.assertEqual(FIRST, grade([hyp(1, "deployment")], answer, True).result)
        self.assertEqual(FIRST, grade([hyp(1, "code_change", NAMED)], answer, True).result)
        self.assertEqual(MISSED, grade([hyp(1, "code_change", OTHER)], answer, True).result)

    def test_an_unfinished_investigation_is_missed(self) -> None:
        self.assertEqual(MISSED, grade([hyp(1, "code_change", NAMED)], Answer("commit", SHA), False).result)

    def test_no_hypotheses_is_missed(self) -> None:
        self.assertEqual(MISSED, grade([], Answer("commit", SHA), True).result)


if __name__ == "__main__":
    unittest.main()
