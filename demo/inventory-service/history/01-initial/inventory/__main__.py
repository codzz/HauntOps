"""Minimal HTTP entry point: POST /reservations with {"sku": ..., "quantity": ..., "warehouse": optional}."""

import json
from http.server import BaseHTTPRequestHandler, HTTPServer

from inventory.reservations import OutOfStock, reserve

STOCK: dict[str, dict[str, int]] = {"main": {"sku-1": 100}, "north": {"sku-1": 20}}


class Handler(BaseHTTPRequestHandler):
    def do_POST(self) -> None:  # noqa: N802
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        try:
            result = reserve(STOCK, body)
            self.send_response(201)
            payload = {"sku": result.sku, "quantity": result.quantity, "warehouse": result.warehouse}
        except OutOfStock as ex:
            self.send_response(409)
            payload = {"error": str(ex)}
        self.end_headers()
        self.wfile.write(json.dumps(payload).encode())


if __name__ == "__main__":
    HTTPServer(("0.0.0.0", 8000), Handler).serve_forever()