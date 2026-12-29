"""
Recognises log messages that report a standard failure of another system: a full disk, a refused connection, an
unavailable database, refused access, a used-up limit and so on. Fixed patterns, no model. The result quotes the log line, so a hypothesis that uses it
says nothing the log does not say.

Errors that arise inside this code, such as an invalid SQL query or a null reference, are not listed here. A listed
failure can still follow from a code change, such as a request that no longer sends its token: the quote says what
happened, not whose fault it is.
"""

from __future__ import annotations

import re

from hauntops_worker.safety import redact, truncate

QUOTE_LIMIT = 200

# The first pattern that matches a line wins, so the more specific failures come first.
_FAILURES: tuple[tuple[str, re.Pattern[str]], ...] = tuple((what, re.compile(pattern, re.IGNORECASE)) for what, pattern in (
    ("a disk or storage quota was full",
     r"no space left on device|\bENOSPC\b|disk quota exceeded|not enough space on the disk"),
    ("a host name could not be resolved",
     r"\bENOTFOUND\b|\bEAI_AGAIN\b|UnknownHostException|no such host|name or service not known|temporary failure in name resolution"),
    ("a secure connection to another system could not be set up",
     r"CERTIFICATE_VERIFY_FAILED|certificate has expired|SSLHandshakeException"),
    ("the database was unavailable or did not answer",
     r"SqlException\b.*(?:timeout expired|network-related|transport-level)|remaining connection slots|too many connections"
     r"|the database system is (?:starting up|shutting down|in recovery mode)|server closed the connection unexpectedly"),
    ("a network connection was refused",
     r"\bECONNREFUSED\b|connection refused|actively refused"),
    ("a network connection was dropped",
     r"\bECONNRESET\b|connection reset|socket hang up|broken pipe"),
    ("another system refused access",
     r"\b(?:returned|responded with|replied with|answered)\b[^\n]{0,30}\b40[13]\b|does not indicate success: 40[13]\b"
     r"|\b40[13] (?:client error|unauthorized|forbidden)|\bAccessDenied\b|access denied for user|password authentication failed"
     r"|\bInvalidAccessKeyId\b|\bExpiredToken\b|\binvalid[_ ]api[_ ]key\b"),
    ("a limit set by another system was reached",
     r"\b(?:returned|responded with|replied with|answered)\b[^\n]{0,30}\b429\b|does not indicate success: 429\b"
     r"|\btoo many requests\b|\brate limit (?:was )?exceeded\b|\bquota (?:was )?exceeded\b|\bThrottlingException\b"),
    ("a server in a cluster could not accept the request",
     r"\bnot the leader\b|\bleader not available\b|LEADER_NOT_AVAILABLE|NotLeaderFor|\bnot (?:the )?primary\b|NotWritablePrimary"
     r"|against a read[- ]only replica|not enough (?:in-sync )?replicas|NOT_ENOUGH_REPLICAS"),
    ("a database copy was behind the original",
     r"\breplica\b[^\n]{0,40}\bbehind\b|\breplication lag\b"),
    ("another system answered with a web page instead of data",
     r"'<' is an invalid start of a value|unexpected token '?<|while parsing value: <|content type text/html"),
    ("another system answered with an error response",
     r"\b(?:returned|responded with|replied with|answered)\b[^\n]{0,30}\b50[234]\b|does not indicate success: 50[234]\b"
     r"|\b50[234] (?:server error|bad gateway|service unavailable|gateway time-?out)"),
    ("a call to another system timed out",
     r"\bETIMEDOUT\b|(?:read|connection|connect) timed out|(?:read|connect|connection) ?timeout|SocketTimeoutException"),
))
# Stack frames name classes and files, not what failed; request lines report this service's own answer.
_SKIPPED_LINE = re.compile(r"\s*(?:at\s|File \"|(?:GET|HEAD|POST|PUT|PATCH|DELETE|OPTIONS)\s)")


def _quote(line: str, match: re.Match[str]) -> str:
    if match.end() <= QUOTE_LIMIT:
        return truncate(line.strip(), QUOTE_LIMIT)
    return truncate(line[match.start():].strip(), QUOTE_LIMIT)


def find_outside_failure(message: str) -> dict[str, str] | None:
    """What failed and the redacted log line that says so, or None. The last matching line wins: it is the root error
    in a Python traceback and in a Java "Caused by" chain."""
    for line in reversed(redact(message).splitlines()):
        if _SKIPPED_LINE.match(line):
            continue
        for what, pattern in _FAILURES:
            match = pattern.search(line)
            if match:
                return {"what": what, "quote": _quote(line, match)}
    return None
