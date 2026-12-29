"""Tests for the benchmark runner's incident sets. Run: python -m unittest discover -s benchmark -p "test_*.py"."""

from __future__ import annotations

import unittest

from run import load_scenarios, summary_lines

META = {"date": "2026-01-01", "commit": "abc", "version": "0", "modelMode": "replay"}


def row(incident: str, result: str, number: int) -> dict[str, object]:
    return {"id": incident, "set": number, "language": "python", "category": "direct", "rank": 1, "result": result, "status": "Completed"}


class SetTests(unittest.TestCase):
    def test_a_scenario_without_a_set_belongs_to_the_first(self) -> None:
        self.assertEqual({1: 25, 2: 12, 3: 12}, {n: len(load_scenarios(set(), n)) for n in (1, 2, 3)})
        self.assertEqual(49, len(load_scenarios(set())))

    def test_each_set_has_its_own_totals(self) -> None:
        text = "\n".join(summary_lines([row("B01", "first", 1), row("O01", "missed", 2), row("O02", "first", 2)], META))
        self.assertIn("## Set 1\n\n- First: 1 of 1", text)
        self.assertIn("## Set 2\n\n- First: 1 of 2", text)
        self.assertNotIn("of 3", text)

    def test_one_set_alone_keeps_the_plain_layout(self) -> None:
        text = "\n".join(summary_lines([row("B01", "first", 1)], META))
        self.assertNotIn("## Set", text)


if __name__ == "__main__":
    unittest.main()
