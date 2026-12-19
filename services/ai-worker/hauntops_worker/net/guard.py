"""
Checks a user-entered address before the worker connects to it: HTTPS only, and never a private, loopback, link-local or
unspecified address unless the installation sets HAUNTOPS_ALLOW_PRIVATE_HOSTS=true. The API checks too, when the
address is saved; this second check covers DNS that changed since.
"""

from __future__ import annotations

import ipaddress
import socket
from collections.abc import Callable, Iterable
from typing import Any
from urllib.parse import urlsplit

import httpcore
import httpx

SWITCH = "HAUNTOPS_ALLOW_PRIVATE_HOSTS"


class OutboundRefused(Exception):
    """The address may not be used. The message is shown to users."""


def is_private(address: str) -> bool:
    ip = ipaddress.ip_address(address)
    if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped is not None:
        ip = ip.ipv4_mapped
    return bool(ip.is_private or ip.is_loopback or ip.is_link_local or ip.is_unspecified or ip.is_reserved or ip.is_multicast
                or (isinstance(ip, ipaddress.IPv4Address) and ip in ipaddress.ip_network("100.64.0.0/10")))


def check_url(url: str, allow_private: bool) -> None:
    parts = urlsplit(url)
    if parts.scheme != "https" or not parts.hostname:
        raise OutboundRefused("The address must use HTTPS.")
    if allow_private:
        return
    host = parts.hostname
    try:
        addresses = [host] if _is_literal(host) else sorted({info[4][0] for info in socket.getaddrinfo(host, parts.port or 443)})
    except socket.gaierror:
        raise OutboundRefused(f"The host {host} could not be resolved.") from None
    if not addresses:
        raise OutboundRefused(f"The host {host} could not be resolved.")
    if any(is_private(a.split("%")[0]) for a in addresses):
        raise OutboundRefused(f"The host {host} is on a private or local network address. If it is meant to be reachable from "
                              f"this installation, set {SWITCH}=true in .env.")


def _is_literal(host: str) -> bool:
    try:
        ipaddress.ip_address(host)
    except ValueError:
        return False
    return True


Resolver = Callable[[str, int], list[str]]


def _resolve(host: str, port: int) -> list[str]:
    # getaddrinfo's order is the system's preference; keep it.
    return list(dict.fromkeys(str(info[4][0]) for info in socket.getaddrinfo(host, port, type=socket.SOCK_STREAM)))


class _GuardedBackend(httpcore.NetworkBackend):
    """Resolves the host itself, refuses private addresses, and connects to an address it checked (no second lookup)."""

    def __init__(self, allow_private: bool, resolve: Resolver) -> None:
        self._inner = httpcore.SyncBackend()
        self._allow_private = allow_private
        self._resolve = resolve

    def connect_tcp(self, host: str, port: int, timeout: float | None = None, local_address: str | None = None,
                    socket_options: Iterable[Any] | None = None) -> httpcore.NetworkStream:
        try:
            addresses = [host] if _is_literal(host) else self._resolve(host, port)
        except OSError:
            raise httpcore.ConnectError(f"The host {host} could not be resolved.") from None
        if not addresses:
            raise httpcore.ConnectError(f"The host {host} could not be resolved.")
        if not self._allow_private and any(is_private(a.split("%")[0]) for a in addresses):
            raise httpcore.ConnectError(f"The host {host} resolved to a private or local network address, so it was not contacted. "
                                        f"If it is meant to be reachable from this installation, set {SWITCH}=true in .env.")
        # TLS still verifies the certificate against the host name: httpcore passes the original host for SNI.
        # A host can have addresses this network cannot route (IPv6 inside Docker), so try each one in turn.
        for address in addresses[:-1]:
            try:
                return self._inner.connect_tcp(address, port, timeout, local_address, socket_options)
            except (httpcore.ConnectError, httpcore.ConnectTimeout):
                continue
        return self._inner.connect_tcp(addresses[-1], port, timeout, local_address, socket_options)

    def connect_unix_socket(self, path: str, timeout: float | None = None,
                            socket_options: Iterable[Any] | None = None) -> httpcore.NetworkStream:
        raise httpcore.ConnectError("Unix sockets are not used for user-entered hosts.")

    def sleep(self, seconds: float) -> None:
        self._inner.sleep(seconds)


class GuardedTransport(httpx.HTTPTransport):
    """An httpx transport whose connections only ever go to public addresses (unless private ones are allowed)."""

    def __init__(self, allow_private: bool, resolve: Resolver | None = None) -> None:
        super().__init__()
        self._pool._network_backend = _GuardedBackend(allow_private, resolve or _resolve)  # noqa: SLF001


def guarded_transport(allow_private: bool, resolve: Resolver | None = None) -> GuardedTransport:
    return GuardedTransport(allow_private, resolve)
