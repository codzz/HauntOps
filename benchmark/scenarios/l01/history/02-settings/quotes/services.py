from pathlib import Path

import yaml

SETTINGS_FILE = Path(__file__).resolve().parent.parent / "config" / "services.yaml"


def service_url(name: str) -> str:
    ports = yaml.safe_load(SETTINGS_FILE.read_text())["ports"]
    return f"http://{name}.internal.example.test:{ports[name]}"
