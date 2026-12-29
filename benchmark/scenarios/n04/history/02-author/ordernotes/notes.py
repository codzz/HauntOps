def add_note(connection, order_id: str, text: str, author: str = "") -> None:
    with connection.cursor() as cursor:
        cursor.execute("INSERT INTO order_notes (order_id, text, author) VALUES (%s, %s, %s)", (order_id, text, author))
    connection.commit()


def read_notes(connection, order_id: str) -> list[str]:
    with connection.cursor() as cursor:
        cursor.execute("SELECT text FROM order_notes WHERE order_id = %s", (order_id,))
        return [row[0] for row in cursor.fetchall()]
