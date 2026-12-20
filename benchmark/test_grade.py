"""Tests for the benchmark grader. Run: python -m unittest discover -s benchmark -p "test_*.py"."""

from __future__ import annotations

import unittest

from grade import FIRST, MISSED, TOP3, Answer, grade

SHA = "a16d42b9c0ffee0123456789abcdef0123456789"


def hyp(rank: int, kind: str, explanation: str = "") -> dict[str, object]:
    return {"rank": rank, "kind": kind, "explanation": explanation}


NAMED = f"Commit {SHA[:10]} changed PriceCalculator.Total."
OTHER = "Commit 0000000000 changed the README."
# The analyst's fixed wording, copied from the first run's transcripts: it names no system, commit or error.
STOCK_OUTSIDE = "The errors originate outside this repository: in a dependency, the runtime, the database or another service."
STOCK_DEPLOYMENT = ("A deployment or release shortly before the errors changed something besides application code "
                    "(configuration, dependencies or infrastructure).")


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

    def test_outside_answer_counts_an_outside_hypothesis_that_names_the_cause(self) -> None:
        answer = Answer("outside_repository", None, ("ECONNREFUSED", "cache server"))
        named = "Every request fails with ECONNREFUSED to the cache; the cause is outside this repository."
        self.assertEqual(FIRST, grade([hyp(1, "outside_repository", named)], answer, True).result)

    def test_outside_answer_does_not_count_the_stock_outside_hypothesis(self) -> None:
        answer = Answer("outside_repository", None, ("SqlException", "failover", "failed over"))
        self.assertEqual(MISSED, grade([hyp(1, "outside_repository", STOCK_OUTSIDE)], answer, True).result)

    def test_outside_answer_needs_outside_repository_kind(self) -> None:
        answer = Answer("outside_repository", None, ("ECONNREFUSED",))
        self.assertEqual(MISSED, grade([hyp(1, "code_change", "ECONNREFUSED after commit X")], answer, True).result)

    def test_outside_answer_matches_the_cause_case_insensitively(self) -> None:
        answer = Answer("outside_repository", None, ("No space left",))
        named = "OSError: no space left on device while writing exports."
        self.assertEqual(FIRST, grade([hyp(1, "outside_repository", named)], answer, True).result)

    def test_deployment_answer_counts_any_hypothesis_naming_the_shipped_commit(self) -> None:
        answer = Answer("deployment", SHA)
        self.assertEqual(FIRST, grade([hyp(1, "deployment", NAMED)], answer, True).result)
        self.assertEqual(FIRST, grade([hyp(1, "other_change", NAMED)], answer, True).result)
        self.assertEqual(MISSED, grade([hyp(1, "code_change", OTHER)], answer, True).result)

    def test_deployment_answer_does_not_count_the_stock_deployment_hypothesis(self) -> None:
        self.assertEqual(MISSED, grade([hyp(1, "deployment", STOCK_DEPLOYMENT)], Answer("deployment", SHA), True).result)

    def test_an_outside_answer_without_cause_terms_is_rejected(self) -> None:
        with self.assertRaises(ValueError):
            grade([hyp(1, "outside_repository", STOCK_OUTSIDE)], Answer("outside_repository", None), True)

    def test_an_unfinished_investigation_is_missed(self) -> None:
        self.assertEqual(MISSED, grade([hyp(1, "code_change", NAMED)], Answer("commit", SHA), False).result)

    def test_no_hypotheses_is_missed(self) -> None:
        self.assertEqual(MISSED, grade([], Answer("commit", SHA), True).result)


if __name__ == "__main__":
    unittest.main()
