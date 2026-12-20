from exports.export import write_csv


def test_writes_header_and_rows(tmp_path):
    out = write_csv([{"id": "1", "total": "9.50"}], tmp_path / "out" / "orders.csv")
    assert out.read_text(encoding="utf-8").splitlines() == ["id,total", "1,9.50"]


def test_empty_export_has_a_header(tmp_path):
    assert (write_csv([], tmp_path / "empty.csv")).read_text(encoding="utf-8").strip() == "id"
