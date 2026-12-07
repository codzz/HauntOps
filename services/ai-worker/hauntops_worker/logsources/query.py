"""
The {services} placeholder in owner-written queries. Service names are escaped for the target language, so a name can
never change the query around it.
"""

from __future__ import annotations

PLACEHOLDER = "{services}"
_REGEX_META = set("\\.+*?()|[]{}^$")


def _quoted(text: str) -> str:
    """Escaped for the inside of a double-quoted string in PromQL, LogQL or KQL."""
    return text.replace("\\", "\\\\").replace('"', '\\"')


def regex_alternation(services: list[str]) -> str:
    """For PromQL and LogQL `=~"..."`: each name matched literally, alternatives joined with |. No names match anything."""
    if not services:
        return ".+"
    return "|".join(_quoted("".join("\\" + c if c in _REGEX_META else c for c in s)) for s in services)


def kql_list(services: list[str]) -> str:
    """For KQL `dynamic([...])`: quoted, comma-separated names. Empty when there are none."""
    return ",".join(f'"{_quoted(s)}"' for s in services)


def render(template: str, value: str) -> str:
    return template.replace(PLACEHOLDER, value)
