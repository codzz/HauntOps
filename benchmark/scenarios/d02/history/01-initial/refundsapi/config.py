import os

REQUIRED = ("PAYMENTS_URL", "REFUND_LIMIT")


class MissingSetting(Exception):
    pass


def load(environ=os.environ) -> dict[str, str]:
    missing = [name for name in REQUIRED if not environ.get(name)]
    if missing:
        raise MissingSetting(f"Missing required setting {missing[0]}")
    return {name: environ[name] for name in REQUIRED}
