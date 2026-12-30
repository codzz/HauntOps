"""A C# edit that only renames local variables is the same code. Anything the new name could reach is a change."""

from __future__ import annotations

import time
from pathlib import Path

import pytest

from hauntops_worker.analyzers.equivalence import same_code

HISTORY = Path(__file__).parents[3] / "benchmark" / "scenarios" / "b08" / "history"
QUOTE = "src/Shipping/ShippingQuote.cs"


def method(body: str, members: str = "") -> str:
    return f"using System;\nclass A : B\n{{\n    {members}\n    int M(int p)\n    {{\n        {body}\n    }}\n}}\n"


def same(before: str, after: str) -> bool:
    forward, back = same_code("a.cs", before, after), same_code("a.cs", after, before)
    assert forward == back
    return forward


def test_the_benchmark_commit_that_renames_two_locals_is_the_same_code() -> None:
    if not HISTORY.is_dir():
        pytest.skip("the benchmark scenarios are not part of this copy")
    before, after = ((HISTORY / step / QUOTE).read_text(encoding="utf-8") for step in ("02-per-item", "03-rename"))
    assert before != after and same(before, after)
    assert not same(before, after.replace("shippingTotal / itemCount", "shippingTotal * itemCount"))
    assert not same(before, after.replace("shippingTotal / itemCount", "itemCount / shippingTotal"))


@pytest.mark.parametrize(("before", "after"), [
    ("int a = p; return a;", "int x = p; return x;"),
    ("int a = p, b = a; return a - b;", "int x = p, y = x; // One note.\n return x\n - y;"),
    ("int a = 0; a += p; a++; return -a;", "int x = 0; x += p; x++; return -x;"),
    ("const int a = 1; return checked(a + p);", "const int x = 1; return checked(x + p);"),
    ("for (int i = 0; i < p; i++) { p -= i; } return p;", "for (int n = 0; n < p; n++) { p -= n; } return p;"),
    ("using (var a = Open()) { return a + p; }", "using (var x = Open()) { return x + p; }"),
    ("using var a = Open(); return a + p;", "using var x = Open(); return x + p;"),
    ("if (p > 1) { int a = 1; return a; } else { int a = 2; return a; }", "if (p > 1) { int x = 1; return x; } else { int x = 2; return x; }"),
    ("if (p > 1) { int a = 1; return a; } int b = 2; return b;", "if (p > 1) { int x = 1; return x; } int y = 2; return y;"),
    ("switch (p) { case 1: int a = 2; return a; default: a = 3; return a; }", "switch (p) { case 1: int x = 2; return x; default: x = 3; return x; }"),
    ("var a = Open(); if (a is null) { throw E; } return (int)a;", "var x = Open(); if (x is null) { throw E; } return (int)x;"),
    ("int a = p; return a;", "int value = p; return value;"),  # "value" is a keyword in setters only
    ("int größe = p; return größe;", "int höhe = p; return höhe;"),
    # Only what is not renamed may be in a call, a lambda or a string.
    ('int a = p; Log("a", $"{p}", () => p); return a;', 'int x = p; Log("a", $"{p}", () => p); return x;'),
    ("int a = p; return Math.Max(a, Math.Abs(a - 1));", "int x = p; return Math.Max(x, Math.Abs(x - 1));"),
])
def test_renamed_locals_are_the_same_code(before: str, after: str) -> None:
    assert same(method(before), method(after))
    assert same(method(before).replace("\n", "\r\n"), method(after).replace("\n", "\r\n"))


@pytest.mark.parametrize(("before", "after"), [
    # More than a rename.
    ("int a = p; return a / 2;", "int x = p; return x * 2;"),
    ("int a = p; return a + 1;", "int x = p; return x + 2;"),
    ("int a = 1, b = p; return a - b;", "int b = 1, a = p; return a - b;"),
    ("int a = 1, b = p; return a - b;", "int x = 1, y = p; return y - x;"),
    ("int a = 1, b = p; return a - b;", "int x = 1, y = p; return x - x;"),
    ("int a = 1; { int b = p; return b; }", "int x = 1; { int x = p; return x; }"),
    ("int a = 1; int b = p; return a - b;", "int b = 1; int a = p; return b - a;"),  # certain only without a name used twice
    # A name that is left over, or was there already, can mean a field, an inherited member or a type.
    ("int a = p; return a;", "int x = p; return a;"),
    ("int a = p; return x;", "int x = p; return x;"),
    ("int a = p; return a;", "int p = p; return p;"),
    ("int a = p; return this.a + a;", "int x = p; return this.a + x;"),
    ("{ int a = p; } return a;", "{ int x = p; } return x;"),
    ("if (p > 1) { int a = 1; return a; } a = 2; return p;", "if (p > 1) { int x = 1; return x; } x = 2; return p;"),
    ("if (p > 1) { int a = 1; return a; } return a;", "if (p > 1) { int x = 1; return x; } return a;"),
    ("for (int i = 0; i < p; i++) { } return i;", "for (int n = 0; n < p; n++) { } return n;"),
    ("switch (a) { case 1: int a = 2; return a; } return p;", "switch (x) { case 1: int x = 2; return x; } return p;"),
    ('int a = p; Log($"{a}"); return a;', 'int x = p; Log($"{a}"); return x;'),
    ("int a = p; return @a;", "int x = p; return @a;"),
    ("int a = p; return \\u0061;", "int x = p; return \\u0061;"),
    # A local named like its type: "Rate.Format" can be a static member before, and an instance member after.
    ("var Rate = Open(); Func<string, string> f = Rate.Format; return p;", "var rate = Open(); Func<string, string> f = rate.Format; return p;"),
    ("var a = Open(); return a.Size;", "var x = Open(); return x.Size;"),
    # Not a use of the local.
    ("int a = p; return a.a;", "int x = p; return x.x;"),
    ("int a = p; F(a: 1); return a;", "int x = p; F(x: 1); return x;"),
    ("int a = p; var c = new C { a = 1 }; return a;", "int x = p; var c = new C { x = 1 }; return x;"),
    ("int a = p; a c = null; return a;", "int x = p; x c = null; return x;"),
    ("int a = p; return (a)p;", "int x = p; return (x)p;"),
    ("int a = p; if (E is a) { } return a;", "int x = p; if (E is x) { } return x;"),
    ("int a = p; a: goto a;", "int x = p; x: goto x;"),
    # Not a local variable of the method.
    ("int F(int a) { return a; } return F(p);", "int F(int x) { return x; } return F(p);"),
    ("int a() { return 1; } return p;", "int x() { return 1; } return p;"),
    ("int F() { int a = 1; return a; } return p;", "int F() { int x = 1; return x; } return p;"),
    ("Run(a => a); return p;", "Run(x => x); return p;"),
    ("Run(() => { int a = 1; return a; }); return p;", "Run(() => { int x = 1; return x; }); return p;"),
    ("foreach (var a in E) { p = a; } return p;", "foreach (var x in E) { p = x; } return p;"),
    ("F(out var a); return a;", "F(out var x); return x;"),
    ("if (E is int a) { return a; } return p;", "if (E is int x) { return x; } return p;"),
    ("var (a, b) = E; return a;", "var (x, b) = E; return x;"),
    ("try { } catch (Exception a) { throw a; } return p;", "try { } catch (Exception x) { throw x; } return p;"),
    # The name, or the text of the expression, reaches the running program.
    ("int a = p; Log(nameof(a)); return a;", "int x = p; Log(nameof(x)); return x;"),
    ("int a = p; E = new { a }; return a;", "int x = p; E = new { x }; return x;"),
    ("int a = p; var t = (a, 1); return p;", "int x = p; var t = (x, 1); return p;"),
    ("int a = p; ArgumentNullException.ThrowIfNull(a); return a;", "int x = p; ArgumentNullException.ThrowIfNull(x); return x;"),
    ("int a = p; Check(a > 0); return a;", "int x = p; Check(x > 0); return x;"),
    ("int a = p; Math.Check(a); return a;", "int x = p; Math.Check(x); return x;"),
    ("int a = p; return Own.Math.Max(a, 1);", "int x = p; return Own.Math.Max(x, 1);"),
    ("int a = p; return Math.Max(a.Get(), 1);", "int x = p; return Math.Max(x.Get(), 1);"),
    ("var a = p; a.Should(); return p;", "var x = p; x.Should(); return p;"),
    ("var a = p; a.Size.Should(); return p;", "var x = p; x.Size.Should(); return p;"),
    ("var a = p; foreach (var q in a) { } return p;", "var x = p; foreach (var q in x) { } return p;"),
    ("var a = p; a?.Should(); return p;", "var x = p; x?.Should(); return p;"),
    ("int a = p; return new C(a).Size;", "int x = p; return new C(x).Size;"),
    ("int a = p; return E[a];", "int x = p; return E[x];"),
    ("int a = p; var c = new L { a }; return p;", "int x = p; var c = new L { x }; return p;"),
    ("int a = p; L c = [a]; return p;", "int x = p; L c = [x]; return p;"),
    ("int a = p; E = () => a; return p;", "int x = p; E = () => x; return p;"),
    ("int a = p; E = delegate { return a; }; return p;", "int x = p; E = delegate { return x; }; return p;"),
    ("int a = p; E = from r in L where r > a select r; return p;", "int x = p; E = from r in L where r > x select r; return p;"),
    ("E = from a in L select a; return p;", "E = from x in L select x; return p;"),
    ('int a = p; Log($"{a}"); return a;', 'int x = p; Log($"{x}"); return x;'),
    ('int a = p; Log($"""{a}"""); return a;', 'int x = p; Log($"""{x}"""); return x;'),
    # Names with a meaning of their own, or written in more than one way.
    *[(f"int a = p; return a;", f"int {name} = p; return {name};") for name in ("_", "var", "dynamic", "await", "nameof", "field", "@a", "@int", "@x")],
    ("int \u00e9 = p; return \u00e9;", "int e\u0301 = p; return e\u0301;"),
    # Which declaration counts depends on the build.
    ("\n#if DEBUG\n int a = p;\n#endif\n return a;", "\n#if DEBUG\n int x = p;\n#endif\n return x;"),
    # Not readable.
    ("int a = p; return a +;", "int x = p; return x +;"),
])
def test_a_rename_that_may_matter_is_a_change(before: str, after: str) -> None:
    assert not same(method(before), method(after))


@pytest.mark.parametrize(("before", "after"), [
    ("class A { int a; int M() { return a; } }", "class A { int x; int M() { return x; } }"),
    ("class A { int M(int a) { return a; } }", "class A { int M(int x) { return x; } }"),
    ("class A { int a => 1; }", "class A { int x => 1; }"),
    ("class A { int M() { int a = 1; return a; } int a; }", "class A { int M() { int x = 1; return x; } int x; }"),
    ("int a = 1; return a;", "int x = 1; return x;"),
    ("using Math = Own.Math; class A { int M() { int a = 1; return Math.Max(a, 2); } }",
     "using Math = Own.Math; class A { int M() { int x = 1; return Math.Max(x, 2); } }"),
    ("class Math { } class A { int M() { int a = 1; return Math.Max(a, 2); } }",
     "class Math { } class A { int M() { int x = 1; return Math.Max(x, 2); } }"),
])
def test_names_outside_a_method_body_are_not_locals(before: str, after: str) -> None:
    assert not same(before, after)


def test_each_method_has_its_own_names() -> None:
    two = "class A {{ int M() {{ int {0} = 1; return {0}; }} int N() {{ int {1} = 2; return {1}; }} }}"
    assert same(two.format("a", "a"), two.format("x", "x"))
    assert same(two.format("a", "a"), two.format("x", "y"))
    assert same(two.format("a", "b"), two.format("x", "b"))
    # The other way round, the new name is already in the file.
    assert same_code("a.cs", two.format("a", "a"), two.format("x", "a"))
    assert not same_code("a.cs", two.format("x", "a"), two.format("a", "a"))
    assert not same(two.format("a", "a"), two.format("x", "x").replace("= 2", "= 3"))


def test_a_new_name_that_the_file_already_has_is_a_change() -> None:
    text = "class A {{ int M() {{ int {0} = 1; return {0}; }} int x; }}"
    assert not same_code("a.cs", text.format("a"), text.format("x"))


def test_a_rename_is_only_ignored_in_csharp() -> None:
    assert not same_code("a.py", "def f():\n    a = 1\n    return a\n", "def f():\n    x = 1\n    return x\n")
    assert not same_code("a.ts", "function f() { const a = 1; return a; }", "function f() { const x = 1; return x; }")


def rename_in(text: str) -> tuple[str, str]:
    before = method("int a = p; return a;") + text
    return before, before.replace("int a = p; return a;", "int x = p; return x;")


@pytest.mark.parametrize(("before", "after", "expected"), [
    (method("int a = p; return " + " + ".join(["a"] * 20_000) + ";"), method("int x = p; return " + " + ".join(["x"] * 20_000) + ";"), False),
    (method("{ int a = 1; a++; } " * 5_000 + "return p;"), method("{ int x = 1; x++; } " * 5_000 + "return p;"), False),
    (*rename_in("\n" * 100_000), True),
    (*rename_in("class C { string s = " + '$"{' * 60 + "1" + '}"' * 60 + "; string t = $\"" + "word " * 20_000 + '"; }'), True),
    (*rename_in("class C { string s = " + '$"{' * 60 + '$"' + "word " * 20_000 + '"' + '}"' * 60 + "; }"), True),
], ids=["one long expression", "many locals", "blank lines", "nested strings", "a long text in nested strings"])
def test_large_files_do_not_take_long(before: str, after: str, expected: bool) -> None:
    start = time.process_time()
    assert same_code("a.cs", before, after) is expected
    assert time.process_time() - start < 5  # each of these took far longer, or far more memory, when read carelessly
