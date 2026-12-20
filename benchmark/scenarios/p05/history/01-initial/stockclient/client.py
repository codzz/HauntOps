from pathlib import Path

import httpx
import yaml

SETTINGS_FILE = Path(__file__).resolve().parent.parent / "config" / "settings.yaml"


def load_settings(path: Path = SETTINGS_FILE) -> dict:
    return yaml.safe_load(path.read_text())["stock_api"]


def fetch_stock(sku: str, settings: dict | None = None) -> int:
    cfg = settings or load_settings()
    response = httpx.get(f"{cfg['base_url']}/stock/{sku}", timeout=cfg["timeout"])
    response.raise_for_status()
    return int(response.json()["on_hand"])
