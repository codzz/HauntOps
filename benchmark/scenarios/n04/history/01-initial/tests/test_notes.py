from ordernotes.notes import add_note, read_notes


class Database:
    def __init__(self):
        self.rows, self.committed = [], False

    def cursor(self):
        return self

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def execute(self, sql, values):
        if sql.startswith("INSERT"):
            self.rows.append(values)

    def fetchall(self):
        return [(row[1],) for row in self.rows]

    def commit(self):
        self.committed = True


def test_a_saved_note_can_be_read():
    database = Database()
    add_note(database, "o-1", "Leave at the door")
    assert database.committed and read_notes(database, "o-1") == ["Leave at the door"]
