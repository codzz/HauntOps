PORTS = {"pricing": 8071, "stock": 8072}


def service_url(name: str) -> str:
    return f"http://{name}.internal.example.test:{PORTS[name]}"
