"""
Two facts about commits: whether one changes behaviour at all, and whether it changes something the failing code calls.
Every test builds a real git repository and investigates a stack frame against it.
"""

from __future__ import annotations

import ast
import os
import random
import subprocess
from dataclasses import dataclass, field
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

import pytest

from hauntops_worker.agents.code_investigator import LogSource, investigate
from hauntops_worker.analyzers import references_csharp
from hauntops_worker.analyzers.references import Scope
from hauntops_worker.analyzers.treesitter import CSharpAnalyzer
from hauntops_worker.repos import LocalGitRepository, RepositoryUnavailable
from hauntops_worker.repos.archive import TreeCache
from hauntops_worker.repos.base import FileTree

INCIDENT = datetime(2026, 3, 2, 12, 0, tzinfo=UTC)


@dataclass(frozen=True)
class History:
    """A git repository built one commit at a time, an hour apart."""

    root: Path
    subjects: list[str] = field(default_factory=list)

    def git(self, *args: str, at: datetime = INCIDENT) -> str:
        env = {**os.environ, "GIT_AUTHOR_DATE": at.isoformat(), "GIT_COMMITTER_DATE": at.isoformat()}
        run = subprocess.run(["git", "-c", "user.name=Dev", "-c", "user.email=dev@example.test", "-c", "core.autocrlf=false", *args],
                             cwd=self.root / "repo", env=env, capture_output=True, text=True, check=True)
        return run.stdout.strip()

    def commit(self, subject: str, files: dict[str, str | None], *, before: tuple[str, ...] = ()) -> str:
        """Commits the given contents (None deletes the file), after running one git command if given."""
        if before:
            self.git(*before)
        for path, text in files.items():
            file = self.root / "repo" / path
            if text is None:
                file.unlink()
                continue
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(text.encode("utf-8"))
        count = len(self.subjects)
        self.subjects.append(subject)
        self.git("add", "-A")
        self.git("commit", "-m", subject, at=INCIDENT - timedelta(hours=48 - count))
        return self.git("rev-parse", "HEAD")

    def investigate(self, log: str, repo: LocalGitRepository | None = None) -> tuple[dict[str, Any], dict[str, dict[str, Any]]]:
        """The output, and each commit's evidence metadata with its summary, by subject."""
        adapter = repo or LocalGitRepository(self.root, "repo")
        output, evidence = investigate(lambda: adapter, branch="main", incident_at=INCIDENT, window_end=INCIDENT,
                                       logs=[LogSource("log-1", "Live", [log])], project_origin="Live")
        commits = {e.title.split(": ", 1)[1]: {**e.metadata, "summary": e.summary, "excerpt": e.excerpt} for e in evidence if e.type == "Commit"}
        return output.model_dump(mode="json"), commits


@pytest.fixture
def history(tmp_path: Path) -> History:
    (tmp_path / "repo").mkdir()
    result = History(tmp_path)
    result.git("init", "-b", "main")
    return result


def python_frame(path: str, line: int, name: str) -> str:
    return f'Traceback (most recent call last):\n  File "/app/{path}", line {line}, in {name}\nKeyError: 1'


def csharp_frame(symbol: str) -> str:
    return f"System.Exception: no\n   at {symbol}()"


def script_frame(path: str, line: int, name: str) -> str:
    return f"TypeError: no\n    at {name} (/app/{path}:{line}:5)"


PY = '''import json

LIMIT = 3


def load(text, strict=False):
    """Read a value."""
    value = json.loads(text)
    if strict:
        value = value["x y"]
    return value
'''
CS = '''using System;

namespace Shop;

public class Loader
{
    // Reads one value.
    public string Load(string id)
    {
        var text = $"id {id}";
        return text + "a  b";
    }
}
'''
TS = '''import { read } from "./read";

export function load(id: string): string {
  // Reads one value.
  const text = `id  ${id}`;
  return read(text) + "a  b";
}
'''


# ---- comments and layout --------------------------------------------------------------------------------------------


@pytest.mark.parametrize(("path", "before", "after", "log"), [
    ("shop/load.py", PY, PY.replace("    if strict:", "    # Only for new callers.\n\n    if strict:").replace("(text, strict=False)", "(\n    text, strict=False\n)"),
     python_frame("shop/load.py", 13, "load")),
    ("src/Loader.cs", CS, CS.replace("// Reads one value.", "// Reads a value.\n    /* Never\n       empty. */").replace('        return', '\n        // Joined.\n        return'),
     csharp_frame("Shop.Loader.Load")),
    ("src/load.ts", TS, TS.replace("// Reads one value.", "// Reads a value.\n").replace("read(text)", "read(\n    text\n  )"),
     script_frame("src/load.ts", 8, "load")),
])
def test_a_commit_of_comments_and_layout_is_not_blamed(history: History, path: str, before: str, after: str, log: str) -> None:
    history.commit("Start", {path: before})
    history.commit("Explain", {path: after})
    output, commits = history.investigate(log)
    assert len(output["suspects"]) == 1  # the frame does map to the code the commit edits
    commit = commits["Explain"]
    assert commit["noCodeEffect"] is True
    assert commit["touchesSuspects"] == [] and commit["calledBySuspects"] == []
    assert output["suspects"][0]["changedBy"] == []
    assert "Changes only comments, layout or the names of local variables" in commit["summary"] and "Changes lines inside" not in commit["summary"]
    assert not any("Explain" in f for f in output["findings"])


@pytest.mark.parametrize(("path", "before", "after", "log"), [
    ("shop/load.py", PY, PY.replace("if strict:", "if not strict:  # Reads"), python_frame("shop/load.py", 8, "load")),
    ("src/Loader.cs", CS, CS.replace('"a  b"', '"a b"'), csharp_frame("Shop.Loader.Load")),
    ("src/load.ts", TS, TS.replace("read(text)", "read(id)"), script_frame("src/load.ts", 5, "load")),
])
def test_a_commit_that_changes_code_is_still_reported(history: History, path: str, before: str, after: str, log: str) -> None:
    history.commit("Start", {path: before})
    sha = history.commit("Change", {path: after})
    output, commits = history.investigate(log)
    assert commits["Change"]["noCodeEffect"] is False and commits["Change"]["touchesSuspects"]
    assert output["suspects"][0]["changedBy"] == [sha]
    assert "names of local variables" not in commits["Change"]["summary"]


COMMENTED = PY.replace("LIMIT = 3", "# Highest count.\nLIMIT = 3")


@pytest.mark.parametrize(("name", "files", "before"), [
    ("a second file changes code", {"shop/load.py": COMMENTED, "shop/other.py": "X = 2\n"}, ()),
    ("a file in another language", {"shop/load.py": COMMENTED, "settings.yaml": "a: 1 # note\n"}, ()),
    ("an added file", {"shop/load.py": COMMENTED, "shop/new.py": "# Empty.\n"}, ()),
    ("a deleted file", {"shop/load.py": COMMENTED, "shop/other.py": None}, ()),
    ("a renamed file", {"shop/load.py": COMMENTED}, ("mv", "shop/other.py", "shop/moved.py")),
    ("a file that no longer parses", {"shop/load.py": COMMENTED, "shop/other.py": "X = (1\n"}, ()),
    ("a changed file mode", {"shop/load.py": COMMENTED}, ("update-index", "--chmod=+x", "shop/load.py")),
])
def test_one_file_that_may_matter_is_enough(history: History, name: str, files: dict[str, str | None], before: tuple[str, ...]) -> None:
    if "mode" in name:
        history.git("config", "core.fileMode", "false")
    history.commit("Start", {"shop/load.py": PY, "shop/other.py": "X = 1\n", "settings.yaml": "a: 1\n"})
    history.commit("Mixed", files, before=before)
    _, commits = history.investigate("no frames")
    assert commits["Mixed"]["noCodeEffect"] is False, name


def test_first_commits_and_merges_are_never_called_harmless(history: History) -> None:
    history.commit("Start", {"shop/load.py": "# Nothing yet.\n"})
    history.git("checkout", "-b", "side")
    history.commit("Side", {"shop/load.py": "# Nothing.\n"})
    history.git("checkout", "main")
    history.commit("Main", {"shop/other.py": "X = 1\n"})
    history.git("merge", "--no-ff", "-m", "Merge", "side", at=INCIDENT - timedelta(hours=1))
    _, commits = history.investigate("no frames")
    assert {s: c["noCodeEffect"] for s, c in commits.items()} == {"Start": False, "Side": True, "Main": False, "Merge": False}


def test_a_diff_that_was_cut_is_never_called_harmless(history: History) -> None:
    history.commit("Start", {"shop/load.py": PY})
    history.commit("Explain", {"shop/load.py": COMMENTED})

    class Cut(LocalGitRepository):
        def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
            return super().diff(commit, max_bytes)[0], True

    _, commits = history.investigate("no frames", Cut(history.root, "repo"))
    assert commits["Explain"]["noCodeEffect"] is False


def test_older_versions_are_read_only_for_commits_that_look_harmless(history: History) -> None:
    """A hosted repository downloads the whole commit for each version read."""
    history.commit("Start", {"shop/load.py": PY})
    parent = history.commit("Change", {"shop/load.py": PY.replace("LIMIT = 3", "LIMIT = 4")})
    harmless = history.commit("Explain", {"shop/load.py": COMMENTED.replace("LIMIT = 3", "LIMIT = 4")})
    history.commit("Change again", {"shop/load.py": COMMENTED.replace("LIMIT = 3", "LIMIT = 5")})
    read: list[str] = []

    class Counting(LocalGitRepository):
        def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
            read.append(commit)
            return super().read_files(commit, paths, max_bytes)

    _, commits = history.investigate("no frames", Counting(history.root, "repo"))
    head = history.git("rev-parse", "HEAD")
    assert {sha for sha in read if sha != head} == {harmless}  # the version before it follows from the diff
    assert parent not in read and commits["Explain"]["noCodeEffect"] is True


def test_a_hosted_repository_downloads_at_most_three_more_commits(history: History) -> None:
    """The cache of a hosted adapter holds two commits, so every other version read is a download."""
    text = PY
    history.commit("Start", {"shop/load.py": text})
    for n in range(12):  # comment commits and code commits in turn, so no two compared commits are neighbours
        text = f"# Note {n}.\n{text}" if n % 2 else text.replace(f"LIMIT = {n + 3}" if n else "LIMIT = 3", f"LIMIT = {n + 5}")
        history.commit(f"C{n}", {"shop/load.py": text})
    loads: list[str] = []

    class Hosted(LocalGitRepository):
        trees = TreeCache(lambda sha: loads.append(sha) or {})  # type: ignore[func-returns-value]

        def list_files(self, commit: str, max_files: int) -> FileTree:
            self.trees.get(commit)
            return super().list_files(commit, max_files)

        def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
            self.trees.get(commit)
            return super().read_file(commit, path, max_bytes)

        def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
            self.trees.get(commit)
            return super().read_files(commit, paths, max_bytes)

    output, commits = history.investigate(python_frame("shop/load.py", 14, "load"), Hosted(history.root, "repo"))
    assert loads[0] == history.git("rev-parse", "HEAD") and len(loads) <= 4
    assert [commits[f"C{n}"]["noCodeEffect"] for n in (11, 9, 7, 5)] == [True, True, True, False]
    assert any("3 most recent were compared" in text for text in output["limitations"])


@pytest.mark.parametrize("seed", range(6))
def test_the_version_before_a_commit_follows_from_its_diff(history: History, seed: int) -> None:
    from hauntops_worker.analyzers.diffs import before_text, sections
    rng = random.Random(seed)
    text = "".join(f"line {rng.randrange(9)}\r\n" if rng.random() < 0.2 else f"-- {rng.randrange(9)}\n" for _ in range(60))
    history.commit("Start", {"a.py": text})
    repo = LocalGitRepository(history.root, "repo")
    for n in range(8):
        lines = text.splitlines(keepends=True)
        for _ in range(rng.randrange(1, 5)):
            at = rng.randrange(len(lines) + 1)
            lines[at:at + rng.randrange(4)] = [f"++ {rng.randrange(99)}\n" for _ in range(rng.randrange(3))]
        after = "".join([*lines, f"n {n}\n"])
        sha = history.commit(f"C{n}", {"a.py": after})
        assert before_text(sections(repo.diff(sha, 100_000)[0])[0], after) == text
        assert before_text(sections(repo.diff(sha, 100_000)[0])[0], "other\n" + after) is None
        text = after


def test_a_version_that_cannot_be_read_leaves_the_commit_unknown_and_says_so(history: History) -> None:
    history.commit("Start", {"shop/load.py": PY})
    harmless = history.commit("Explain", {"shop/load.py": COMMENTED})
    history.commit("Change", {"shop/load.py": COMMENTED.replace("LIMIT = 3", "LIMIT = 4")})  # so that it is not the head

    class Failing(LocalGitRepository):
        def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
            if commit == harmless:
                raise RepositoryUnavailable("too large")
            return super().read_files(commit, paths, max_bytes)

    output, commits = history.investigate("no frames", Failing(history.root, "repo"))
    assert output["status"] == "completed" and commits["Explain"]["noCodeEffect"] is False
    assert any(harmless[:10] in text and "too large" in text for text in output["limitations"])


# ---- called by the failing code -------------------------------------------------------------------------------------


def called(history: History, files: dict[str, str], edits: dict[str, tuple[str, str]], log: str) -> list[str]:
    """What the failing code calls, of the declarations a commit with the given replacements changes."""
    history.commit("Start", files)
    changed = {}
    for path, (old, new) in edits.items():
        assert files[path].count(old) == 1
        changed[path] = files[path].replace(old, new)
    history.commit("Edit", changed)
    output, commits = history.investigate(log)
    assert output["suspects"], "the frame must map to a symbol"
    assert commits["Start"]["calledBySuspects"] == []  # it creates every file, so it changes nothing
    names: list[str] = commits["Edit"]["calledBySuspects"]
    assert ("which the failing code calls." in commits["Edit"]["summary"]) == bool(names)
    assert all(name in commits["Edit"]["summary"] for name in names)
    return names


RATES = '''TABLE = {
    "DE": 19,
}


def rate(country):
    """The rate of a country."""
    return TABLE[country]


def label(country):
    return country


class Store:
    limit = 10

    def __init__(self, name):
        self.name = name

    def find(self, key):
        return key
'''


@pytest.mark.parametrize(("importing", "body", "edit", "expected"), [
    ("from shop.rates import rate", "rate(c)", ("TABLE[country]", "TABLE.get(country)"), ["shop.rates.rate"]),
    ("from shop.rates import rate as r", "r(c)", ("TABLE[country]", "TABLE.get(country)"), ["shop.rates.rate"]),
    ("from .rates import rate", "rate(c)", ("TABLE[country]", "TABLE.get(country)"), ["shop.rates.rate"]),
    ("from . import rates", "rates.rate(c)", ("TABLE[country]", "TABLE.get(country)"), ["shop.rates.rate"]),
    ("import shop.rates", "shop.rates.rate(c)", ("TABLE[country]", "TABLE.get(country)"), ["shop.rates.rate"]),
    ("from shop import rates as x", "x.TABLE[c]", ('"DE": 19', '"DE": 20'), ["shop.rates.TABLE"]),
    ("from shop.rates import Store", "Store(c).find(1)", ("return key", "return [key]"), ["shop.rates.Store.find"]),
    ("from shop.rates import Store", "Store(c)", ("self.name = name", "self.name = str(name)"), ["shop.rates.Store.__init__"]),
    ("from shop.rates import Store", "Store.limit", ("limit = 10", "limit = 11"), ["shop.rates.Store.limit"]),
    # Not referred to, only mentioned, one step further away, or hidden by a local name.
    ("from shop.rates import rate", "rate(c)", ("return country", "return country.upper()"), []),
    ("from shop.rates import rate", "'label'  # label(c)", ("return country", "return country.upper()"), []),
    ("from shop.rates import label", "label(c)", ('"DE": 19', '"DE": 20'), []),
    ("from shop.rates import label", "[label for label in c]", ("return country", "return country.upper()"), []),
    ("from other.rates import label", "label(c)", ("return country", "return country.upper()"), []),
    ("import unknown", "unknown.make().find(1)", ("return key", "return [key]"), []),
])
def test_python_calls_are_followed_through_imports(history: History, importing: str, body: str, edit: tuple[str, str],
                                                   expected: list[str]) -> None:
    caller = f"{importing}\n\n\ndef total(c):\n    return {body}\n"
    files = {"shop/__init__.py": "", "shop/rates.py": RATES, "shop/total.py": caller}
    assert called(history, files, {"shop/rates.py": edit}, python_frame("shop/total.py", 5, "total")) == expected


def test_a_python_table_read_by_a_function_in_the_same_file_counts(history: History) -> None:
    files = {"src/shop/__init__.py": "", "src/shop/rates.py": RATES}
    assert called(history, files, {"src/shop/rates.py": ('"DE": 19', '"DE": 20')},
                  python_frame("shop/rates.py", 8, "rate")) == ["src.shop.rates.TABLE"]


@pytest.mark.parametrize(("files", "edit", "log", "value", "reader"), [
    ({"shop/__init__.py": "", "shop/rates.py": RATES, "shop/total.py": "from shop.rates import rate\n\n\ndef total(c):\n    return rate(c)\n"},
     ("shop/rates.py", '"DE": 19', '"DE": 20'), python_frame("shop/total.py", 5, "total"), "shop.rates.TABLE", "shop.rates.rate"),
    ({"src/rates.ts": "const TABLE = { DE: 19 };\nexport function rate(c: string) {\n  return TABLE[c];\n}\n",
      "src/total.ts": 'import { rate } from "./rates";\nexport function total(c: string) {\n  return rate(c);\n}\n'},
     ("src/rates.ts", "DE: 19", "DE: 20"), script_frame("src/total.ts", 3, "total"), "TABLE", "rate"),
    ({"src/Rates.cs": "namespace Shop;\npublic static class Rates\n{\n    static readonly int[] Table = { 1 };\n    public static int For(int i) => Table[i];\n}\n",
      "src/Total.cs": "namespace Shop;\npublic class Total\n{\n    public int Run() => Rates.For(1);\n}\n"},
     ("src/Rates.cs", "{ 1 }", "{ 2 }"), csharp_frame("Shop.Total.Run"), "Shop.Rates.Table", "Shop.Rates.For"),
])
def test_a_table_read_by_the_called_function_counts(history: History, files: dict[str, str], edit: tuple[str, str, str], log: str,
                                                    value: str, reader: str) -> None:
    path, old, new = edit
    assert called(history, files, {path: (old, new)}, log) == [value]
    _, commits = history.investigate(log)
    assert f"Changes {value}, read by {reader}, which the failing code calls." in commits["Edit"]["summary"]


def test_only_values_are_followed_past_the_called_function(history: History) -> None:
    rates = "def inner(c):\n    return c\n\n\ndef rate(c):\n    return inner(c)\n"
    files = {"shop/__init__.py": "", "shop/rates.py": rates, "shop/total.py": "from shop.rates import rate\n\n\ndef total(c):\n    return rate(c)\n"}
    assert called(history, files, {"shop/rates.py": ("    return c\n", "    return [c]\n")}, python_frame("shop/total.py", 5, "total")) == []


def test_a_table_read_elsewhere_in_a_named_class_is_not_followed(history: History) -> None:
    rates = 'TABLE = {"DE": 19}\n\n\nclass Store:\n    def find(self, key):\n        return key\n\n    def rate(self, key):\n        return TABLE[key]\n'
    files = {"shop/__init__.py": "", "shop/rates.py": rates, "shop/total.py": "from shop.rates import Store\n\n\ndef total(c):\n    return Store().find(c)\n"}
    assert called(history, files, {"shop/rates.py": ("19", "20")}, python_frame("shop/total.py", 5, "total")) == []


def test_declarations_that_share_a_full_name_are_left_out(history: History) -> None:
    rates = "import os\n\nif os.name == 'nt':\n    def rate(c):\n        return 1\nelse:\n    def rate(c):\n        return 2\n"
    files = {"shop/__init__.py": "", "shop/rates.py": rates, "shop/total.py": "from shop.rates import rate\n\n\ndef total(c):\n    return rate(c)\n",
             "one/RateTable.cs": CS_RATES, "two/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller("RateTable.For(c)")}
    edits = {"shop/rates.py": ("return 1", "return 3"), "one/RateTable.cs": FOR}
    log = python_frame("shop/total.py", 5, "total") + "\n" + csharp_frame("Shop.Orders.Totals.Total")
    assert called(history, files, edits, log) == []


def test_python_methods_are_found_through_self_fields_and_annotations(history: History) -> None:
    service = '''from shop.rates import Store


class Service:
    def __init__(self, store: Store):
        self.store = store

    def run(self, other: "x", key):
        return self.store.find(key), self.check(key)

    def check(self, key):
        return key


def use(store: Store | None, thing):
    return store.find(1)
'''
    files = {"shop/__init__.py": "", "shop/rates.py": RATES, "shop/service.py": service}
    edits = {"shop/rates.py": ("return key", "return [key]"), "shop/service.py": ("        return key", "        return bool(key)")}
    assert called(history, files, edits, python_frame("shop/service.py", 9, "run")) == ["shop.rates.Store.find", "shop.service.Service.check"]
    _, commits = history.investigate(python_frame("shop/service.py", 16, "use"))
    assert commits["Edit"]["calledBySuspects"] == ["shop.rates.Store.find"]


def test_a_python_name_that_could_mean_two_things_is_left_out(history: History) -> None:
    caller = "try:\n    from shop.rates import rate\nexcept ImportError:\n    from shop.old import rate\n\n\ndef total(c, store):\n    return rate(c), store.find(c)\n"
    files = {"shop/__init__.py": "", "shop/rates.py": RATES, "shop/old.py": "def rate(c):\n    return 0\n", "shop/total.py": caller}
    edits = {"shop/rates.py": ("TABLE[country]", "TABLE.get(country)"), "shop/old.py": ("return 0", "return 1")}
    assert called(history, files, edits, python_frame("shop/total.py", 8, "total")) == []


CS_RATES = '''using System.Collections.Generic;

namespace Shop.Rates;

public static class RateTable
{
    private static readonly Dictionary<string, int> Rates = new()
    {
        ["DE"] = 19,
    };

    public static int For(string country)
    {
        return Rates[country];
    }

    public static int Twice(this int value)
    {
        return value * 2;
    }

    public static string Label(string country)
    {
        return country;
    }
}

public class Store
{
    public Store(string name) { Name = name; }
    public string Name { get; set; }
    public string Find(string id)
    {
        return id;
    }
    public string Read(int id) => "one";
    public string Read(string id) => "two";
}
'''


def cs_caller(body: str, using: str = "using Shop.Rates;") -> str:
    return f'''{using}

namespace Shop.Orders;

public class Totals(Store store)
{{
    private readonly Store _field = store;

    public object Total(string c, Store given, int number, List<int> list)
    {{
        return {body};
    }}

    private string Check(string c)
    {{
        return c;
    }}
}}
'''


FOR = ("return Rates[country];", "return Rates[country.Trim()];")
FIND = ("return id;", "return id.Trim();")


@pytest.mark.parametrize(("body", "edit", "expected"), [
    ("RateTable.For(c)", FOR, ["Shop.Rates.RateTable.For"]),
    ("Shop.Rates.RateTable.For(c)", FOR, ["Shop.Rates.RateTable.For"]),
    ("store.Find(c)", FIND, ["Shop.Rates.Store.Find"]),
    ("_field?.Find(c)", FIND, ["Shop.Rates.Store.Find"]),
    ("this._field.Find(c)", FIND, ["Shop.Rates.Store.Find"]),
    ("given.Find(c)", FIND, ["Shop.Rates.Store.Find"]),
    ("new Store(c)", ("{ Name = name; }", "{ Name = name.Trim(); }"), ["Shop.Rates.Store..ctor"]),
    ("number.Twice()", ("value * 2", "value + value"), ["Shop.Rates.RateTable.Twice"]),
    # Not referred to, only mentioned, a member of something else, or an overload that cannot be told apart.
    ("RateTable.For(c)", ("return country;", "return country.Trim();"), []),
    ('"RateTable.Label" /* RateTable.Label(c) */', ("return country;", "return country.Trim();"), []),
    ("Unknown.Label(c)", ("return country;", "return country.Trim();"), []),
    ("c.Find(c)", FIND, []),
    ("c.Twice()", ("value * 2", "value + value"), []),
    ("list.Twice()", ("value * 2", "value + value"), []),
    ("c.Length.Twice()", ("value * 2", "value + value"), []),
    ("store.Read(1)", ('"one"', '"three"'), []),
])
def test_csharp_calls_are_followed_through_types(history: History, body: str, edit: tuple[str, str], expected: list[str]) -> None:
    files = {"src/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller(body)}
    assert called(history, files, {"src/RateTable.cs": edit}, csharp_frame("Shop.Orders.Totals.Total")) == expected


def test_csharp_members_of_the_same_type_are_found(history: History) -> None:
    files = {"src/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller("Check(c)")}
    assert called(history, files, {"src/Totals.cs": ("return c;", "return c.Trim();")},
                  csharp_frame("Shop.Orders.Totals.Total")) == ["Shop.Orders.Totals.Check"]


@pytest.mark.parametrize(("body", "expected"), [
    ("x++;", ["Shop.C.x"]),
    ("return new { Name = x };", ["Shop.C.x"]),
    ("return new { x };", ["Shop.C.x"]),
    ("list.ForEach(y => y += x);", ["Shop.C.x"]),
    ("list.ForEach(x => x++);", []),
    ("list.Sort((x, y) => x - y);", []),
    ("list.ForEach(delegate(int x) { x++; });", []),
    ("var (x, y) = (1, 2); x++;", []),
    ("var (y, (z, x)) = (1, (2, 3)); x++;", []),
    ("foreach (var (y, x) in pairs) { y += x; }", []),
    ("return from x in list select x;", []),
    ("return from y in list let x = y select x;", []),
    ("return from y in list join x in list on y equals x select y;", []),
    ("return from y in list group y by y into x select x;", []),
    ("if (o is Pair(var y, var x)) y += x;", []),
    ("if (o is { Length: 1 } x) Use(x);", []),
    ("int.TryParse(text, out var x);", []),
    ("return nameof(x);", []),
    ("return nameof(C.x);", []),
    ("return new { x = 1 };", []),
    ("return pair with { x = 1 };", []),
    ("return (x: 1, y: 2);", []),
    ("goto x; x: return 1;", []),
])
def test_a_csharp_name_bound_by_the_method_or_used_as_a_label_is_not_a_field(body: str, expected: list[str]) -> None:
    text = f"namespace Shop;\npublic class C\n{{\n    int x = 1;\n\n    object Run(object o, List<int> list)\n    {{\n        {body}\n    }}\n}}\n"
    symbols = CSharpAnalyzer().symbols("src/C.cs", text)
    run = next(s for s in symbols if s.name == "Run")
    found = references_csharp.references(run, text, Scope(frozenset({"src/C.cs"}), tuple(symbols)))
    assert [name for _, name in found if name == "Shop.C.x"] == expected


NOTED = {
    "py": ("shop/rates.py", '"""Rates."""\n\n\ndef rate(c):\n    """The rate.\n\n    Of a country.\n    """\n    # Checked before.\n    return 1\n\n\ndef other():\n    return 1.5\n'),
    "ts": ("src/rates.ts", "export function rate(c: string) {\n  /*\n   * Checked before.\n     or not.\n   */\n  return 1;\n}\nexport const other = 1.5;\n"),
    "cs": ("src/Rates.cs", "namespace Shop;\npublic static class Rates\n{\n    public static int For(int i)\n    {\n        /* Checked before.\n           or not. */\n        return 1;\n    }\n    static double Other = 1.5;\n}\n"),
}


@pytest.mark.parametrize(("language", "old", "new", "expected"), [
    ("py", "Of a country.", "Of one country.", False), ("py", "    Of a country.\n", "", False),
    ("py", "# Checked before.", "# Checked.", False), ("py", "    # Checked before.\n", "", False),
    ("py", "    return 1\n\n", "    return 2\n\n", True), ("py", "    return 1\n\n", "    # return 1\n\n", True),
    ("py", "    return 1\n\n", "\n", True),
    ("ts", "* Checked before.", "* Checked.", False), ("ts", "     or not.", "     or so.", False), ("ts", "   * Checked before.\n", "", False),
    ("ts", "  return 1;", "  return 2;", True), ("ts", "  return 1;", "  // return 1;", True), ("ts", "  return 1;\n", "", True),
    ("cs", "or not. */", "or so. */", False), ("cs", "        return 1;", "        // return 1;", True),
])
def test_only_lines_with_code_change_a_called_function(history: History, language: str, old: str, new: str, expected: bool) -> None:
    """The commit changes other code too, so it is not a commit without effect."""
    path, text = NOTED[language]
    callers = {"py": ("shop/total.py", "from shop.rates import rate\n\n\ndef total(c):\n    return rate(c)\n", python_frame("shop/total.py", 5, "total")),
               "ts": ("src/total.ts", 'import { rate } from "./rates";\nexport function total(c: string) {\n  return rate(c);\n}\n', script_frame("src/total.ts", 3, "total")),
               "cs": ("src/Total.cs", "namespace Shop;\npublic class Total\n{\n    public int Run() => Rates.For(1);\n}\n", csharp_frame("Shop.Total.Run"))}
    caller, source, log = callers[language]
    history.commit("Start", {path: text, caller: source, "shop/__init__.py": ""})
    assert text.count(old) == 1
    history.commit("Edit", {path: text.replace(old, new).replace("1.5", "2.5")})
    _, commits = history.investigate(log)
    assert commits["Edit"]["noCodeEffect"] is False
    assert commits["Edit"]["calledBySuspects"] == ([{"py": "shop.rates.rate", "ts": "rate", "cs": "Shop.Rates.For"}[language]] if expected else [])


@pytest.mark.parametrize("new", ["    # LIMIT = 1\n", ""])
def test_a_python_line_after_a_method_is_not_the_methods(history: History, new: str) -> None:
    """Commented out or removed, the class constant was outside the method that the failing code calls."""
    text = "class Store:\n    def find(self):\n        return 1\n    LIMIT = 1\n\n\ndef use(store: Store):\n    return store.find()\n"
    history.commit("Start", {"shop/store.py": text})
    history.commit("Edit", {"shop/store.py": text.replace("    LIMIT = 1\n", new)})
    _, commits = history.investigate(python_frame("shop/store.py", 8 if new else 7, "use"))
    assert "shop.store.Store.find" not in commits["Edit"]["calledBySuspects"]


# ---- large and unusual input ----------------------------------------------------------------------------------------


def _many(language: str, count: int) -> tuple[str, str]:
    if language == "cs":
        return "a.cs", "namespace N {\n" + "".join(f"class C{i} {{ int a; int F() => a; }}\n" for i in range(count)) + "}\n"
    if language == "ts":
        return "a.ts", "".join(f"export class C{i} {{ a = 1; f() {{ return this.a; }} }}\n" for i in range(count))
    return "a.py", "".join(f"class C{i}:\n    a = 1\n    def f(self):\n        return self.a\n" for i in range(count))


@pytest.mark.parametrize("language", ["py", "ts", "cs"])
def test_finding_declarations_takes_time_in_line_with_the_size_of_the_file(monkeypatch: pytest.MonkeyPatch, language: str) -> None:
    """Counted in syntax nodes visited, not in seconds. Four times the classes may not take many more than four times the visits."""
    from hauntops_worker.agents import commit_facts
    from hauntops_worker.analyzers import ANALYZERS, references_script, syntax
    visits = 0

    def counted(original: Any) -> Any:
        def walk(root: Any) -> Any:
            nonlocal visits
            for node in original(root):
                visits += 1
                yield node
        return walk

    for module in (syntax, references_csharp, references_script):
        monkeypatch.setattr(module, "walk", counted(module.walk))
    monkeypatch.setattr(ast, "iter_child_nodes", counted(ast.iter_child_nodes))
    counts = []
    for count in (50, 200):
        path, text = _many(language, count)
        analyzer = next(a for a in ANALYZERS if path.endswith(a.extensions))
        scope = Scope(frozenset({path}), tuple(analyzer.symbols(path, text)))
        visits = 0
        assert len(commit_facts._targets(path, text, scope)) == 3 * count
        counts.append(visits)
    assert counts[1] < 5 * counts[0]


def test_a_very_large_change_is_followed_in_part_and_that_is_reported(history: History, monkeypatch: pytest.MonkeyPatch) -> None:
    from hauntops_worker.agents import commit_facts
    monkeypatch.setattr(commit_facts, "MAX_CALLED_CHARS", 100)
    history.commit("Start", {"src/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller("RateTable.For(c)")})
    history.commit("Edit", {"src/RateTable.cs": CS_RATES.replace(*FOR)})
    output, commits = history.investigate(csharp_frame("Shop.Orders.Totals.Total"))
    assert commits["Edit"]["calledBySuspects"] == []
    assert any("src/RateTable.cs" in text and "too much" in text for text in output["limitations"])


def test_code_nested_too_deeply_to_follow_is_reported(history: History, monkeypatch: pytest.MonkeyPatch) -> None:
    from hauntops_worker.analyzers import references_python

    def too_deep(*_: Any) -> set[Any]:
        raise RecursionError("maximum recursion depth exceeded")

    monkeypatch.setattr(references_python, "references", too_deep)
    history.commit("Start", {"shop/load.py": PY})
    history.commit("Change", {"shop/load.py": PY.replace("LIMIT = 3", "LIMIT = 4")})
    output, commits = history.investigate(python_frame("shop/load.py", 8, "load"))
    assert output["status"] == "completed" and commits["Change"]["calledBySuspects"] == []
    assert any("shop.load.load" in text and "RecursionError" in text for text in output["limitations"])


def test_a_csharp_field_read_by_the_failing_method_counts(history: History) -> None:
    assert called(history, {"src/RateTable.cs": CS_RATES}, {"src/RateTable.cs": ('["DE"] = 19', '["DE"] = 20')},
                  csharp_frame("Shop.Rates.RateTable.For")) == ["Shop.Rates.RateTable.Rates"]


def test_a_csharp_type_name_used_twice_is_told_apart_by_using_or_left_out(history: History) -> None:
    files = {"src/RateTable.cs": CS_RATES, "src/Old.cs": CS_RATES.replace("Shop.Rates", "Shop.Old"),
             "src/Totals.cs": cs_caller("RateTable.For(c)"),
             "src/Both.cs": cs_caller("RateTable.For(c)", "using Shop.Rates;\nusing Shop.Old;").replace("Totals", "Both"),
             "src/None.cs": cs_caller("RateTable.For(c)", "using System;").replace("Totals", "None")}
    edits = {"src/RateTable.cs": FOR, "src/Old.cs": FOR}
    assert called(history, files, edits, csharp_frame("Shop.Orders.Totals.Total")) == ["Shop.Rates.RateTable.For"]
    for name in ("Both", "None"):
        _, commits = history.investigate(csharp_frame(f"Shop.Orders.{name}.Total"))
        assert commits["Edit"]["calledBySuspects"] == [], name


TS_RATES = '''export const TABLE: Record<string, number> = {
  DE: 19,
};

export function rate(country: string): number {
  return TABLE[country];
}

export const label = (country: string): string => {
  return country;
};

export default class Store {
  limit = 10;
  constructor(private readonly name: string) {
    this.limit = 11;
  }
  find(id: string): string {
    return id;
  }
}
'''
TS_RATE = ("return TABLE[country]", "return TABLE[country.trim()]")
TS_FIND = ("return id;", "return id.trim();")
TS_LABEL = ("return country;", "return country.trim();")


@pytest.mark.parametrize(("importing", "body", "edit", "expected"), [
    ('import { rate } from "./rates";', "rate(c)", TS_RATE, ["rate"]),
    ('import { rate as r } from "./rates.js";', "r(c)", TS_RATE, ["rate"]),
    ('import * as rates from "./rates";', "rates.rate(c)", TS_RATE, ["rate"]),
    ('import { TABLE } from "../src/rates";', "TABLE[c]", ("DE: 19", "DE: 20"), ["TABLE"]),
    ('import { label } from "./rates";', "[c].map(label)", TS_LABEL, ["label"]),
    ('import Shop from "./rates";', "new Shop(c)", ("this.limit = 11", "this.limit = 12"), ["Store.constructor"]),
    ('import Shop from "./rates";', "((s: Shop) => s.find(c))(x)", TS_FIND, ["Store.find"]),
    ('const { rate } = require("./rates");', "rate(c)", TS_RATE, ["rate"]),
    ('const rates = require("./rates");', "rates.rate(c)", TS_RATE, ["rate"]),
    # Not referred to, only mentioned, a library's, a property, or hidden by a local name.
    ('import { rate } from "./rates";', "rate(c)", TS_LABEL, []),
    ('import { rate } from "./rates";', "`label` /* label(c) */", TS_LABEL, []),
    ('import { rate } from "rates";', "rate(c)", TS_RATE, []),
    ('import { rate } from "./rates";', "x.rate(c) + { rate: 1 }", TS_RATE, []),
    ('import { label } from "./rates";', "[c].map((label) => label)", TS_LABEL, []),
    ("", "rate(c)", TS_RATE, []),
])
def test_typescript_calls_are_followed_through_imports(history: History, importing: str, body: str, edit: tuple[str, str],
                                                       expected: list[str]) -> None:
    files = {"src/rates.ts": TS_RATES, "src/total.ts": f"{importing}\nexport function total(c: string, x: any) {{\n  return {body};\n}}\n"}
    assert called(history, files, {"src/rates.ts": edit}, script_frame("src/total.ts", 3, "total")) == expected


def test_typescript_methods_are_found_through_this_and_constructor_parameters(history: History) -> None:
    service = '''import Store from "./rates";

export class Service {
  constructor(private readonly store: Store) {}
  run(id: string) {
    return this.check(this.store.find(id));
  }
  check(id: string) {
    return id + "";
  }
}
'''
    files = {"src/rates.ts": TS_RATES, "src/service.ts": service}
    edits = {"src/rates.ts": TS_FIND, "src/service.ts": ('id + ""', "id")}
    assert called(history, files, edits, script_frame("src/service.ts", 6, "Service.run")) == ["Store.find", "Service.check"]


def test_a_commit_that_only_explains_a_called_function_is_not_reported_as_changing_it(history: History) -> None:
    files = {"src/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller("RateTable.For(c)")}
    assert called(history, files, {"src/RateTable.cs": ("        return Rates", "        // Fails for unknown countries.\n        return Rates")},
                  csharp_frame("Shop.Orders.Totals.Total")) == []
    _, commits = history.investigate(csharp_frame("Shop.Orders.Totals.Total"))
    assert commits["Edit"]["noCodeEffect"] is True


def test_suspects_and_the_types_around_them_are_not_reported_as_called(history: History) -> None:
    files = {"src/RateTable.cs": CS_RATES, "src/Totals.cs": cs_caller("RateTable.For(c)")}
    log = csharp_frame("Shop.Orders.Totals.Total") + "\n   at Shop.Rates.RateTable.For()"
    assert called(history, files, {"src/RateTable.cs": FOR}, log) == []
    _, commits = history.investigate(log)
    assert commits["Edit"]["touchesSuspects"] == ["Shop.Rates.RateTable.For"]


def test_commits_that_change_what_the_failing_code_calls_come_before_unrelated_ones(history: History) -> None:
    files = {"shop/__init__.py": "", "shop/rates.py": RATES, "shop/total.py": "from shop.rates import rate\n\n\ndef total(c):\n    return rate(c)\n"}
    history.commit("Start", files)
    history.commit("Called", {"shop/rates.py": RATES.replace("TABLE[country]", "TABLE.get(country)")})
    history.commit("Unrelated", {"shop/other.py": "X = 1\n"})
    _, commits = history.investigate(python_frame("shop/total.py", 5, "total"))
    assert sorted(commits, key=lambda s: commits[s]["rank"]) == ["Called", "Unrelated", "Start"]


def test_a_commit_that_creates_the_failing_code_is_described_as_creating_it(history: History) -> None:
    history.commit("Start", {"README.md": "Shop\n"})
    history.commit("Create", {"shop/load.py": PY})
    output, commits = history.investigate(python_frame("shop/load.py", 8, "load"))
    commit = commits["Create"]
    assert commit["introducesSuspects"] == ["shop.load.load"]
    assert commit["touchesSuspects"] == [] and commit["calledBySuspects"] == [] and commit["noCodeEffect"] is False
    assert "Creates the file(s) that declare shop.load.load." in commit["summary"]
    assert "Changes" not in commit["summary"] and not any("changed" in f for f in output["findings"])
