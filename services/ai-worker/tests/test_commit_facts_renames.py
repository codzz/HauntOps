"""Commits that only rename local variables of C# methods: which are compared, and what the reports say about them."""

from __future__ import annotations

import time

import pytest

from hauntops_worker.agents.commit_facts import MAX_COMPARED_COMMITS, _hunks_may_match
from hauntops_worker.repos import LocalGitRepository

from .test_commit_facts import CS, History, csharp_frame, history  # noqa: F401  (history is a fixture)
from .test_csharp_renames import HISTORY, QUOTE

FRAME = csharp_frame("Shop.Loader.Load")
CODE = CS.replace('var text = $"id {id}";', "var text = id;")
RENAMED = CODE.replace("var text", "var label").replace("return text", "return label")
WORDS = "Changes only comments, layout or the names of local variables"


@pytest.mark.parametrize("after", [
    RENAMED,
    RENAMED.replace("// Reads one value.", "// Reads a value.").replace("return label +", "return label\n            +"),
    RENAMED.replace("\n", "\r\n"),
])
def test_a_commit_that_renames_a_local_is_not_blamed(history: History, after: str) -> None:  # noqa: F811
    history.commit("Start", {"src/Loader.cs": CODE.replace("\n", "\r\n") if "\r\n" in after else CODE})
    history.commit("Rename", {"src/Loader.cs": after})
    output, commits = history.investigate(FRAME)
    commit = commits["Rename"]
    assert commit["noCodeEffect"] is True and WORDS in commit["summary"] and "only comments or layout" not in commit["summary"]
    assert len(output["suspects"]) == 1 and output["suspects"][0]["changedBy"] == []


def test_the_benchmark_commit_that_renames_two_locals_is_not_blamed(history: History) -> None:  # noqa: F811
    if not HISTORY.is_dir():
        pytest.skip("the benchmark scenarios are not part of this copy")
    for step in ("01-initial", "02-per-item", "03-rename"):
        history.commit(step, {QUOTE: (HISTORY / step / QUOTE).read_text(encoding="utf-8")})
    output, commits = history.investigate(csharp_frame("Shipping.ShippingQuote.PerItem"))
    assert {s: c["noCodeEffect"] for s, c in commits.items()} == {"01-initial": False, "02-per-item": False, "03-rename": True}
    assert output["suspects"][0]["changedBy"] == [history.git("rev-parse", "HEAD~1")]


@pytest.mark.parametrize("after", [
    RENAMED.replace('"a  b"', '"a b"'),
    RENAMED.replace("var label = id", "var label = id + id"),
    CODE.replace("var text", "var label"),
    CODE.replace("string id", "string key").replace("text = id", "text = key"),
])
def test_a_commit_that_does_more_than_rename_a_local_is_still_reported(history: History, after: str) -> None:  # noqa: F811
    history.commit("Start", {"src/Loader.cs": CODE})
    sha = history.commit("Change", {"src/Loader.cs": after})
    output, commits = history.investigate(FRAME)
    assert commits["Change"]["noCodeEffect"] is False and output["suspects"][0]["changedBy"] == [sha]
    assert WORDS not in commits["Change"]["summary"]


class Counting(LocalGitRepository):
    """Remembers the commits whose files were read."""

    read: list[str]

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        self.read.append(commit)
        return super().read_files(commit, paths, max_bytes)


def counting(history: History) -> Counting:  # noqa: F811
    repo = Counting(history.root, "repo")
    repo.read = []
    return repo


def test_renames_never_take_the_place_of_a_commit_of_comments_and_layout(history: History) -> None:  # noqa: F811
    history.commit("Start", {"src/Loader.cs": CODE})
    text, name = CODE, "text"
    explained = []
    for n in range(2):
        text = text.replace("public class", f"// Note {n}.\npublic class")
        explained.append(history.commit(f"Explain {n}", {"src/Loader.cs": text}))
    renames = []
    for n in range(4):
        text = text.replace(f"var {name}", f"var label{n}").replace(f"return {name}", f"return label{n}")
        name = f"label{n}"
        renames.append(history.commit(f"Rename {n}", {"src/Loader.cs": text}))
    history.commit("Change", {"src/Loader.cs": text.replace('"a  b"', '"c"')})
    repo = counting(history)
    output, commits = history.investigate("no frames", repo)
    head = history.git("rev-parse", "HEAD")
    assert [sha for sha in repo.read if sha != head] == [explained[1], explained[0], renames[3]]
    assert len(set(repo.read) - {head}) == MAX_COMPARED_COMMITS
    assert [s for s, c in commits.items() if c["noCodeEffect"]] and commits["Rename 2"]["noCodeEffect"] is False
    note = next(text for text in output["limitations"] if "were compared" in text)
    assert note.startswith("6 commits may change only comments, layout or the names of local variables; 3 were compared")


@pytest.mark.parametrize(("path", "before", "after"), [
    ("src/Loader.cs", CODE, CODE.replace("id;", "Clean(id);")),
    ("src/Loader.cs", CODE, CODE.replace('"a  b"', '"c"')),
    ("src/Loader.cs", CODE, CODE.replace("var text", "var id")),  # two names become one
    ("src/Loader.cs", CODE, CODE.replace("string Load", "string Read")),  # no local is declared with the name
    ("src/load.ts", "const a = 1;\nf(a);\n", "const b = 1;\nf(b);\n"),
    ("shop/load.py", "a = 1\nf(a)\n", "b = 1\nf(b)\n"),
])
def test_files_are_not_read_when_the_diff_rules_a_rename_out(history: History, path: str, before: str, after: str) -> None:  # noqa: F811
    history.commit("Start", {path: before})
    history.commit("Change", {path: after})
    history.commit("Later", {"notes.txt": "one"})
    repo = counting(history)
    history.investigate("no frames", repo)
    assert set(repo.read) <= {history.git("rev-parse", "HEAD")}


def test_a_diff_with_many_blank_lines_is_read_quickly() -> None:
    section = "a/a.cs b/a.cs\n@@ -1,9 +1,9 @@\n-int a = 1;\n+int x = 1;\n" + "+\n" * 100_000
    start = time.process_time()
    assert not _hunks_may_match(section)
    assert time.process_time() - start < 5
