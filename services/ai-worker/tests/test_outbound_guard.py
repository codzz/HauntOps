"""User-entered hosts: HTTPS only, and never private addresses unless the installation allows it."""

from __future__ import annotations

import pytest

from hauntops_worker.net.guard import OutboundRefused, check_url, is_private

PRIVATE = ["127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.169.254", "0.0.0.0", "::1", "fc00::1", "fe80::1",
           "::ffff:10.0.0.1"]


@pytest.mark.parametrize("address", PRIVATE)
def test_loopback_private_link_local_and_unspecified_are_private(address: str) -> None:
    assert is_private(address)


@pytest.mark.parametrize("address", ["8.8.8.8", "140.82.112.3", "2606:4700:4700::1111"])
def test_public_addresses_are_not_private(address: str) -> None:
    assert not is_private(address)


def test_https_public_ip_literals_pass() -> None:
    check_url("https://8.8.8.8/group/project", allow_private=False)


def test_http_is_refused() -> None:
    with pytest.raises(OutboundRefused, match="HTTPS"):
        check_url("http://8.8.8.8/x", allow_private=False)


@pytest.mark.parametrize("url", ["https://127.0.0.1/g/p", "https://10.0.0.5/g/p", "https://localhost/g/p"])
def test_private_hosts_are_refused_with_the_switch_named(url: str) -> None:
    with pytest.raises(OutboundRefused, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        check_url(url, allow_private=False)


def test_private_hosts_pass_when_allowed() -> None:
    check_url("https://127.0.0.1/g/p", allow_private=True)


def test_unresolvable_hosts_are_refused_plainly() -> None:
    with pytest.raises(OutboundRefused, match="could not be resolved"):
        check_url("https://no-such-host.invalid/g/p", allow_private=False)


@pytest.mark.parametrize(("value", "expected"), [(None, False), ("false", False), ("true", True), ("TRUE", True)])
def test_the_switch_is_read_from_the_environment(monkeypatch: pytest.MonkeyPatch, value: str | None, expected: bool) -> None:
    from hauntops_worker.config import Settings

    monkeypatch.setenv("HAUNTOPS_DATABASE_URL", "postgresql://u:p@localhost/db")
    if value is None:
        monkeypatch.delenv("HAUNTOPS_ALLOW_PRIVATE_HOSTS", raising=False)
    else:
        monkeypatch.setenv("HAUNTOPS_ALLOW_PRIVATE_HOSTS", value)
    assert Settings.from_env().allow_private_hosts is expected


def test_a_guarded_transport_refuses_a_host_that_resolves_to_a_private_address_when_it_connects() -> None:
    """DNS rebinding: the address checked earlier does not matter, only the one actually connected to."""
    import httpx

    from hauntops_worker.net.guard import guarded_transport

    with httpx.Client(transport=guarded_transport(allow_private=False, resolve=lambda host, port: ["127.0.0.1"])) as client:
        with pytest.raises(httpx.ConnectError, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
            client.get("https://rebinding.example.test/x")


def test_a_guarded_transport_connects_to_the_address_it_checked(monkeypatch: pytest.MonkeyPatch) -> None:
    import httpcore
    import httpx

    from hauntops_worker.net.guard import guarded_transport

    connected: list[str] = []

    def connect_tcp(self: object, host: str, port: int, *args: object, **kwargs: object) -> None:
        connected.append(host)
        raise httpcore.ConnectError("stopped by the test")

    monkeypatch.setattr(httpcore.SyncBackend, "connect_tcp", connect_tcp)
    with httpx.Client(transport=guarded_transport(allow_private=False, resolve=lambda host, port: ["8.8.8.8"])) as client:
        with pytest.raises(httpx.ConnectError, match="stopped by the test"):
            client.get("https://public.example.test/x")
    assert connected == ["8.8.8.8"]


def test_a_guarded_transport_tries_the_next_address_when_one_cannot_be_reached(monkeypatch: pytest.MonkeyPatch) -> None:
    """A host with IPv6 and IPv4 addresses must still work where only IPv4 routes, as in Docker."""
    import httpcore
    import httpx

    from hauntops_worker.net.guard import guarded_transport

    connected: list[str] = []

    def connect_tcp(self: object, host: str, port: int, *args: object, **kwargs: object) -> None:
        connected.append(host)
        raise httpcore.ConnectError(f"{host} stopped by the test")

    monkeypatch.setattr(httpcore.SyncBackend, "connect_tcp", connect_tcp)
    resolve = lambda host, port: ["2606:4700:4700::1111", "8.8.8.8"]  # noqa: E731
    with httpx.Client(transport=guarded_transport(allow_private=False, resolve=resolve)) as client:
        with pytest.raises(httpx.ConnectError, match="8.8.8.8 stopped by the test"):
            client.get("https://dual-stack.example.test/x")
    assert connected == ["2606:4700:4700::1111", "8.8.8.8"]


def test_self_hosted_adapters_use_the_guarded_transport() -> None:
    from hauntops_worker.net.guard import GuardedTransport
    from hauntops_worker.repos.github import GitHubRepository
    from hauntops_worker.repos.gitlab import GitLabRepository

    assert isinstance(GitLabRepository("https://8.8.8.8/g/p", None)._client._transport, GuardedTransport)  # noqa: SLF001
    assert isinstance(GitHubRepository("https://8.8.8.8/o/r", None)._client._transport, GuardedTransport)  # noqa: SLF001
