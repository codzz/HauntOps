"""From a real git repository to ranked hypotheses: the code investigator's commit facts decide what the analyst does."""

from __future__ import annotations

from hauntops_worker.agents.analyst_critic import EvidenceRow, analyse
from hauntops_worker.agents.code_investigator import LogSource, investigate
from hauntops_worker.repos import LocalGitRepository

from .test_commit_facts import INCIDENT, History, history, python_frame  # noqa: F401  (history is a fixture)

BUILD = "from billing.rates import lookup\n\n\ndef build(item):\n    return item['price'] * lookup(item['country'])\n"
RATES = "def lookup(country):\n    return {'NL': 21}[country]\n"


def test_commit_facts_reach_the_hypotheses(history: History) -> None:  # noqa: F811
    history.commit("start", {"billing/__init__.py": "", "billing/invoice.py": BUILD, "billing/rates.py": RATES,
                             "billing/other.py": "LIMIT = 1\n"})
    called = history.commit("change rates", {"billing/rates.py": RATES.replace("21", "9")})
    unrelated = history.commit("change limit", {"billing/other.py": "LIMIT = 2\n"})
    comment = history.commit("explain build", {"billing/invoice.py": BUILD.replace("    return", "    # price times rate\n    return")})

    output, drafts = investigate(lambda: LocalGitRepository(history.root, "repo"), branch="main", incident_at=INCIDENT,
                                 window_end=INCIDENT, logs=[LogSource("log-1", "Live", [python_frame("billing/invoice.py", 6, "build")])],
                                 project_origin="Live")
    rows = [EvidenceRow(str(e.id), e.type, e.provider, e.title, e.reliability, e.origin, e.occurred_at, e.metadata) for e in drafts]
    result, _, ranked = analyse(rows, code_output=output.model_dump(mode="json"), tests_output={}, errors_before=None)

    changes = {d.commit: d for d in ranked if d.kind == "other_change"}
    limitations = result.model_dump(mode="json")["limitations"]
    assert comment not in {d.commit for d in ranked}
    assert any("only comments, layout or the names of local variables" in lim and comment[:10] in lim for lim in limitations)
    assert changes[called].contradicting == [] and "lookup, which the failing code calls" in changes[called].explanation
    assert changes[unrelated].contradicting and changes[unrelated].score < changes[called].score == 0.9
