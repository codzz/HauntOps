"""
Secret formats seen in real logs (from the 2026-12-08 deep analysis): environment-variable names, JSON keys, Basic auth
and provider token prefixes. Every value below is a made-up test value.
"""

from __future__ import annotations

import pytest

from hauntops_worker.safety import redact

CASES = [
    ("DB_PASSWORD=hunter2secret", "hunter2secret"),
    ("GITHUB_TOKEN=abc123def456ghi789", "abc123def456ghi789"),
    ("export STRIPE_SECRET_KEY='sk_live_testvalue000000'", "sk_live_testvalue000000"),
    ("aws_secret_access_key = wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"),
    ('{"password": "hunter2"}', "hunter2"),
    ('{"api_key":"sk-abcdefghijklmnopqrstuvwx"}', "sk-abcdefghijklmnopqrstuvwx"),
    ("{'client_secret': 'cs-test-value-1234'}", "cs-test-value-1234"),
    ('"db.password":"p4ss-w0rd"', "p4ss-w0rd"),
    ("Authorization: Basic dXNlcjpwYXNzd29yZA==", "dXNlcjpwYXNzd29yZA=="),
    ("slack token xoxb-TESTONLY-notarealtoken-000000", "xoxb-TESTONLY-notarealtoken-000000"),
    ("key sk-proj-abcdefghijklmnopqrstuvwxyz0123456789 used", "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789"),
    ("anthropic sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789", "sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789"),
    ("pat github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz0123456789", "github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz0123456789"),
    ("gitlab glpat-abcdefghij0123456789", "glpat-abcdefghij0123456789"),
    ("google AIzaSyA-abcdefghijklmnopqrstuvwxyz01234", "AIzaSyA-abcdefghijklmnopqrstuvwxyz01234"),
    ("posting to https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000", "notarealwebhook000000"),
    ("DefaultEndpointsProtocol=https;AccountName=acct;AccountKey=abcdEFGH1234abcdEFGH1234abcdEFGH1234==;EndpointSuffix=core.windows.net",
     "abcdEFGH1234abcdEFGH1234abcdEFGH1234=="),
    ("SharedAccessSignature=sv=2022-11-02&sig=abcdefghijklmnop%3D", "sig=abcdefghijklmnop"),
    ("x-api-key: 0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef"),
    ("Server=db;Database=app;Uid=sa;Pwd=Sql-Test-Pass1;", "Sql-Test-Pass1"),
    # An ordinary "key: value" in front must not swallow the assignment that follows it.
    ("orders: request failed: password=test-value (attempt 2)", "test-value"),
    ("status=failed:token=abc123def456", "abc123def456"),
    ('{"note": "retry", "password": "hunter2"}', "hunter2"),
]


@pytest.mark.parametrize(("text", "secret"), CASES)
def test_common_secret_formats_are_redacted(text: str, secret: str) -> None:
    out = redact(text)
    assert secret not in out, out
    assert "[REDACTED" in out


@pytest.mark.parametrize("text", [
    "Checkout failed: timeout after 30s calling payments-service",
    "token bucket refilled for tenant 42",
    "password reset email sent to the user",
    "NullReferenceException at OrderService.Mapping.OrderMapper.ToShippingAddress",
    "GET /api/v1/orders?page=2 200 15ms",
    "the secret sauce is caching",
    "basic validation failed",
    "Using basic authentication fallback",
    "tokens_used=1234 max_tokens=4096",
    "PWD=/app/src",
    "csrf_token_valid=false",
    "secrets_manager_region=us-east-1",
    "token_count: 57",
    "passwordless=true",
    "retry_token_bucket.size=50",
])
def test_ordinary_log_text_is_left_alone(text: str) -> None:
    assert redact(text) == text


@pytest.mark.parametrize("line", ["-token" * 1400, "a_" * 4000, "_password" * 900, "x-api-key-" * 800, '"token"' * 1100])
def test_long_hostile_lines_are_redacted_quickly(line: str) -> None:
    # Log lines are up to 8,000 characters and come from the monitored application: no input may make redaction slow.
    import time

    started = time.perf_counter()
    redact(line)
    assert time.perf_counter() - started < 0.2


@pytest.mark.parametrize(("text", "secret"), CASES)
def test_redacting_twice_changes_nothing_more(text: str, secret: str) -> None:
    # Text is redacted at ingestion, in evidence and again before a prompt: a second pass must leave markers as they are.
    once = redact(text)
    assert redact(once) == once
