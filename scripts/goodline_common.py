"""Shared diagnostics for Goodline YouTube & GGC connectivity."""

from __future__ import annotations

import socket
import ssl
import time
import urllib.request
from dataclasses import dataclass


TEST_TARGETS: list[tuple[str, str]] = [
    ("YouTube Web", "www.youtube.com"),
    ("YouTube API", "youtubei.googleapis.com"),
    ("Thumbnails", "i.ytimg.com"),
    ("Goodline GGC rr1", "rr1---sn-xapbiu-3xws.googlevideo.com"),
    ("Goodline GGC rr2", "rr2---sn-xapbiu-3xws.googlevideo.com"),
    ("External CDN", "rr1---sn-4g5ednsd.googlevideo.com"),
]


@dataclass
class ProbeResult:
    label: str
    host: str
    ip: str | None
    ok: bool
    elapsed_ms: int
    detail: str


def probe_tls_host(label: str, host: str, timeout: float = 3.5, socks_port: int | None = None) -> ProbeResult:
    """Test DNS + TCP + TLS handshake for a host, directly or via local SOCKS5."""
    t0 = time.perf_counter()
    try:
        if socks_port is None:
            try:
                ip = socket.gethostbyname(host)
            except OSError as dns_exc:
                # Check if 8.8.8.8 UDP works when system/router IPv6 DNS returns NXDOMAIN
                if _udp_dns_a(host, "8.8.8.8"):
                    ms = int((time.perf_counter() - t0) * 1000)
                    return ProbeResult(label, host, None, False, ms, f"System DNS failed ({dns_exc}), 8.8.8.8 OK -> check IPv6 DNS!")
                raise
            sock = socket.create_connection((ip, 443), timeout=timeout)
        else:
            ip = f"socks5:{socks_port}"
            sock = _connect_socks5("127.0.0.1", socks_port, host, 443, timeout=timeout)

        ctx = ssl.create_default_context()
        ctx.check_hostname = False
        ctx.verify_mode = ssl.CERT_NONE
        with ctx.wrap_socket(sock, server_hostname=host) as ss:
            ver = ss.version() or "TLS"
        ms = int((time.perf_counter() - t0) * 1000)
        return ProbeResult(label, host, ip, True, ms, ver)
    except Exception as exc:
        ms = int((time.perf_counter() - t0) * 1000)
        return ProbeResult(label, host, None, False, ms, str(exc))


def _udp_dns_a(host: str, server: str = "8.8.8.8", timeout: float = 1.5) -> bool:
    import os
    labels = [p.encode("ascii") for p in host.strip(".").split(".") if p]
    qname = b"".join(bytes([len(lbl)]) + lbl for lbl in labels) + b"\x00"
    txid = os.urandom(2)
    pkt = txid + b"\x01\x00\x00\x01\x00\x00\x00\x00\x00\x00" + qname + b"\x00\x01\x00\x01"
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.settimeout(timeout)
            s.sendto(pkt, (server, 53))
            resp, _ = s.recvfrom(512)
            return len(resp) >= 12 and resp[:2] == txid and (resp[6] > 0 or resp[7] > 0)
    except OSError:
        return False


def _connect_socks5(proxy_host: str, proxy_port: int, target_host: str, target_port: int, timeout: float) -> socket.socket:
    sock = socket.create_connection((proxy_host, proxy_port), timeout=timeout)
    sock.settimeout(timeout)
    sock.sendall(b"\x05\x01\x00")
    if sock.recv(2) != b"\x05\x00":
        sock.close()
        raise ConnectionError("SOCKS5 greeting failed")
    host_b = target_host.encode("ascii")
    req = b"\x05\x01\x00\x03" + bytes([len(host_b)]) + host_b + target_port.to_bytes(2, "big")
    sock.sendall(req)
    rep = sock.recv(4)
    if len(rep) < 4 or rep[1] != 0:
        sock.close()
        raise ConnectionError(f"SOCKS5 connect error: {rep!r}")
    atyp = rep[3]
    if atyp == 1:
        sock.recv(6)
    elif atyp == 3:
        ln = sock.recv(1)[0]
        sock.recv(ln + 2)
    elif atyp == 4:
        sock.recv(18)
    return sock


def probe_youtube_http(timeout: float = 5.0) -> tuple[bool, str]:
    """Fetch www.youtube.com/generate_204 directly to verify HTTP over TLS."""
    t0 = time.perf_counter()
    try:
        req = urllib.request.Request(
            "https://www.youtube.com/generate_204",
            headers={"User-Agent": "Mozilla/5.0"},
        )
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            ms = int((time.perf_counter() - t0) * 1000)
            return resp.status in (200, 204), f"HTTP {resp.status} ({ms} ms)"
    except Exception as exc:
        return False, str(exc)


def run_suite(socks_port: int | None = None, timeout: float = 3.5) -> list[ProbeResult]:
    """Run probes across all Goodline YouTube targets."""
    return [probe_tls_host(lbl, host, timeout=timeout, socks_port=socks_port) for lbl, host in TEST_TARGETS]


def print_suite(results: list[ProbeResult]) -> tuple[int, int]:
    ok_count = 0
    for r in results:
        status = "OK  " if r.ok else "FAIL"
        if r.ok:
            ok_count += 1
        ip_str = f" ({r.ip})" if r.ip else ""
        print(f"  [{status}] {r.label:<17} {r.host}{ip_str} -> {r.elapsed_ms} ms | {r.detail}")
    return ok_count, len(results)


if __name__ == "__main__":
    print("Goodline YouTube connectivity check (direct):")
    res = run_suite()
    ok, total = print_suite(res)
    http_ok, http_info = probe_youtube_http()
    print(f"  [{'OK  ' if http_ok else 'FAIL'}] HTTP check        www.youtube.com/generate_204 -> {http_info}")
    print(f"Summary: {ok}/{total} TLS probes passed.")
