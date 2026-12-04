"""Code analyzers: symbols, stack-frame extraction and frame-to-symbol matching. Fixture repositories are DEMO DATA."""

from __future__ import annotations

import json
import subprocess
from pathlib import Path

import jsonschema
import pytest

from hauntops_worker.analyzers import ANALYZERS, build_index, extract_frames
from hauntops_worker.analyzers.python_ast import PythonAnalyzer
from hauntops_worker.analyzers.treesitter import CSharpAnalyzer, TypeScriptAnalyzer
from hauntops_worker.contracts.generated.code_analysis_schema import CodeAnalysis, Kind, MatchedBy
from hauntops_worker.discovery import discover
from hauntops_worker.repos import LocalGitRepository

from .conftest import CONTRACTS

CSHARP = """
namespace Billing.Invoices
{
    public sealed class InvoiceBuilder
    {
        public InvoiceBuilder(int seed) { }
        public string Name { get; init; } = "";
        public Invoice Build(Order order)
        {
            return new Invoice(order.Id);
        }
        private sealed record Line(string Sku, int Quantity);
    }
}
"""

CSHARP_FILE_SCOPED = """namespace Billing.Taxes;
public static class TaxRules
{
    public static decimal For(string country) => country == "DE" ? 0.19m : 0m;
}
"""

TYPESCRIPT = """export class CartService {
  constructor(private readonly api: Api) {}
  async addItem(sku: string): Promise<void> {
    await this.api.post(sku);
  }
}
export function total(items: Item[]): number {
  return items.reduce((s, i) => s + i.price, 0);
}
export const formatPrice = (value: number) => value.toFixed(2);
interface Item { price: number }
"""

PYTHON = """class Cart:
    def add(self, sku):
        def check():
            return sku
        return check()

def total(items):
    return sum(items)
"""


def by_name(symbols: list, qualified: str):  # type: ignore[no-untyped-def]
    return next(s for s in symbols if s.qualifiedName == qualified)


def test_csharp_symbols_have_namespaces_kinds_and_lines() -> None:
    symbols = CSharpAnalyzer().symbols("src/Billing/InvoiceBuilder.cs", CSHARP)
    build = by_name(symbols, "Billing.Invoices.InvoiceBuilder.Build")
    assert build.kind == Kind.method and (build.startLine, build.endLine) == (8, 11)
    assert build.container == "Billing.Invoices.InvoiceBuilder"
    assert by_name(symbols, "Billing.Invoices.InvoiceBuilder..ctor").kind == Kind.constructor
    assert by_name(symbols, "Billing.Invoices.InvoiceBuilder.Name").kind == Kind.property
    assert by_name(symbols, "Billing.Invoices.InvoiceBuilder.Line").kind == Kind.record
    scoped = CSharpAnalyzer().symbols("TaxRules.cs", CSHARP_FILE_SCOPED)
    assert by_name(scoped, "Billing.Taxes.TaxRules.For").startLine == 4


def test_typescript_symbols_include_arrow_functions_and_constructors() -> None:
    symbols = TypeScriptAnalyzer().symbols("src/cart.ts", TYPESCRIPT)
    names = {s.qualifiedName: s.kind for s in symbols}
    assert names["CartService"] == Kind.class_
    assert names["CartService.constructor"] == Kind.constructor
    assert names["CartService.addItem"] == Kind.method
    assert names["total"] == Kind.function and names["formatPrice"] == Kind.function
    assert names["Item"] == Kind.interface


def test_python_symbols_are_qualified_by_module() -> None:
    symbols = PythonAnalyzer().symbols("shop/cart.py", PYTHON)
    names = {s.qualifiedName: s.kind for s in symbols}
    assert names == {"shop.cart.Cart": Kind.class_, "shop.cart.Cart.add": Kind.method,
                     "shop.cart.Cart.add.check": Kind.function, "shop.cart.total": Kind.function}


def test_frames_are_extracted_for_each_language_in_order() -> None:
    text = (
        "boom\n   at Billing.Invoices.InvoiceBuilder.Build(Order order) in /src/Billing/InvoiceBuilder.cs:line 10\n"
        "   at Billing.Api.Program.Main(String[] args)\n"
        '  File "/app/shop/cart.py", line 4, in check\n'
        "    at CartService.addItem (/srv/app/src/cart.ts:4:11)\n"
        "    at /srv/app/src/cart.ts:9:3\n"
    )
    frames = extract_frames(text)
    assert [(f.language, f.path, f.line, f.symbol) for f in frames] == [
        ("C#", "/src/Billing/InvoiceBuilder.cs", 10, "Billing.Invoices.InvoiceBuilder.Build"),
        ("C#", None, None, "Billing.Api.Program.Main"),
        ("Python", "/app/shop/cart.py", 4, "check"),
        ("TypeScript", "/srv/app/src/cart.ts", 4, "CartService.addItem"),
        ("TypeScript", "/srv/app/src/cart.ts", 9, None),
    ]


def test_text_without_frames_yields_none() -> None:
    assert extract_frames("Order 42 failed: payment declined. Retrying at 10:05 (attempt 2).") == []


def test_python_traceback_maps_to_the_enclosing_function(repos_root: Path) -> None:
    repo = LocalGitRepository(repos_root, "inventory-service")
    tree = repo.list_files("main", 1000)
    index = build_index(repo, tree.commit, tree.files, ANALYZERS)
    frames = extract_frames('Traceback (most recent call last):\n  File "/app/inventory/reservations.py", line 22, in reserve\n'
                            "    warehouse = str(item[\"warehouse\"])\nKeyError: 'warehouse'")
    match = index.match(frames[0])
    assert match.matchedBy == MatchedBy.file_and_line
    assert match.symbol is not None and match.symbol.qualifiedName == "inventory.reservations.reserve"
    assert match.symbol.path == "inventory/reservations.py"


def test_dotnet_frame_without_a_file_maps_by_qualified_name(repos_root: Path) -> None:
    repo = LocalGitRepository(repos_root, "sample-ecommerce")
    tree = repo.list_files("main", 1000)
    index = build_index(repo, tree.commit, tree.files, ANALYZERS)
    frames = extract_frames("System.NullReferenceException: Object reference not set to an instance of an object. "
                            "at OrderService.Mapping.OrderMapper.ToShippingAddress(Customer customer)")
    match = index.match(frames[0])
    assert match.matchedBy == MatchedBy.qualified_name and match.candidates == 1
    assert match.symbol is not None and match.symbol.path == "src/OrderService/Mapping/OrderMapper.cs"


def test_library_frames_are_reported_as_unmatched(repos_root: Path) -> None:
    repo = LocalGitRepository(repos_root, "sample-ecommerce")
    tree = repo.list_files("main", 1000)
    index = build_index(repo, tree.commit, tree.files, ANALYZERS)
    match = index.match(extract_frames("at System.Linq.Enumerable.First[TSource](IEnumerable`1 source)")[0])
    assert match.symbol is None and match.matchedBy == MatchedBy.none
    assert "library or the runtime" in match.note


def _git_repo(root: Path, name: str, files: dict[str, str]) -> LocalGitRepository:
    path = root / name
    path.mkdir()
    for rel, text in files.items():
        (path / rel).parent.mkdir(parents=True, exist_ok=True)
        (path / rel).write_text(text, encoding="utf-8")
    env = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.test", "GIT_COMMITTER_NAME": "t",
           "GIT_COMMITTER_EMAIL": "t@example.test", "PATH": __import__("os").environ["PATH"]}
    for args in (["init", "-q", "-b", "main"], ["add", "-A"], ["-c", "commit.gpgsign=false", "commit", "-q", "-m", "test"]):
        subprocess.run(["git", *args], cwd=path, check=True, env=env, capture_output=True)
    return LocalGitRepository(root, name)


def test_ambiguous_paths_and_unsupported_languages_are_limitations(tmp_path: Path) -> None:
    repo = _git_repo(tmp_path, "mixed", {
        "a/handler.py": "def run():\n    return 1\n", "b/handler.py": "def run():\n    return 2\n",
        "cmd/main.go": "package main\nfunc main() {}\n", "broken.py": "def oops(:\n",
    })
    tree = repo.list_files("main", 100)
    index = build_index(repo, tree.commit, tree.files, ANALYZERS)
    match = index.match(extract_frames('File "/srv/handler.py", line 2, in run')[0])
    assert match.symbol is None and match.candidates == 2 and "ambiguous" in match.note
    assert any("Go file(s) were not indexed: no code analyzer for Go" in limit for limit in index.limitations)
    assert any(limit.startswith("broken.py could not be parsed") for limit in index.limitations)

    result = discover(repo, "main")
    support = {s.language: s for s in result.analysisSupport}
    assert support["Python"].supported and "python-ast" in support["Python"].note
    assert not support["Go"].supported


def test_code_analysis_contract_matches_the_schema(repos_root: Path) -> None:
    repo = LocalGitRepository(repos_root, "inventory-service")
    tree = repo.list_files("main", 1000)
    index = build_index(repo, tree.commit, tree.files, ANALYZERS)
    frames = extract_frames('File "/app/inventory/reservations.py", line 22, in reserve')
    analysis = CodeAnalysis(
        schemaVersion=1, commit=tree.commit,
        analyzers=[{"language": a.language, "name": a.name, "version": a.version} for a in ANALYZERS],  # type: ignore[misc]
        filesIndexed=index.files_indexed, symbolsIndexed=len(index.symbols), frames=frames,
        matches=[index.match(f) for f in frames], limitations=index.limitations)
    schema = json.loads((CONTRACTS / "code-analysis.schema.json").read_text(encoding="utf-8"))
    jsonschema.validate(analysis.model_dump(mode="json"), schema)


@pytest.mark.parametrize("text", ["def broken(:\n", "x = (" * 2000])
def test_unparseable_python_raises_a_handled_error(text: str) -> None:
    with pytest.raises((SyntaxError, RecursionError, MemoryError, ValueError)):
        PythonAnalyzer().symbols("bad.py", text)
