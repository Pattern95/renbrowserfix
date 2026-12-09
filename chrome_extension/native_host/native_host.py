"""Chrome Native Messaging Host for YouTube Fix (Goodline).

Manages its own isolated ByeDPI (ciadpi.exe) + 8.8.8.8-DNS HTTP CONNECT proxy
for Chrome only, without touching Windows system proxy or other running processes.
"""

from __future__ import annotations

import concurrent.futures
import json
import os
import select
import socket
import socketserver
import ssl
import struct
import subprocess
import sys
import threading
import time
import http.server
from pathlib import Path
from typing import Any

EXT_DIR = Path(__file__).resolve().parent.parent
ROOT_DIR = EXT_DIR.parent
CIADPI_EXE = ROOT_DIR / "byedpi" / "ciadpi.exe"
HOSTLIST = ROOT_DIR / "lists" / "youtube_domains.txt"
SAVED_STRATEGY_FILE = Path(__file__).resolve().parent / "best_ext_strategy.json"
LOG_FILE = Path(__file__).resolve().parent / "native_host.log"

TEST_TARGETS: list[tuple[str, str]] = [
    ("YouTube Web", "www.youtube.com"),
    ("YouTube API", "youtubei.googleapis.com"),
    ("Thumbnails", "i.ytimg.com"),
    ("Goodline GGC rr1", "rr1---sn-xapbiu-3xws.googlevideo.com"),
    ("Goodline GGC rr2", "rr2---sn-xapbiu-3xws.googlevideo.com"),
    ("External CDN", "rr1---sn-4g5ednsd.googlevideo.com"),
]

STRATEGIES: list[tuple[str, str, list[str]]] = [
    (
        "auto_tlsrec_split",
        "Авто-подбор (TLS Record + Split + Goodline TTL4)",
        [
            "-T", "1", "-u", "600", "-L", "3",
            "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
            "-s", "1", "-d", "3+s", "-M", "h,d", "-A", "t,r,s",
            "-f", "-1", "-t", "4", "-s", "1+s", "-A", "t,r,s",
            "-o", "1", "-s", "1+s", "-A", "t,r,s",
        ],
    ),
    (
        "auto_disorder_first",
        "Авто-подбор (Disorder + HTTP Mod + TLS Record)",
        [
            "-T", "1", "-u", "600", "-L", "3",
            "-s", "1", "-d", "3+s", "-M", "h,d", "-A", "t,r,s",
            "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
            "-f", "-1", "-t", "4", "-s", "1+s", "-A", "t,r,s",
        ],
    ),
    (
        "tlsrec_sni_split",
        "TLS Record + SNI Split",
        ["-r", "1+s", "-s", "1+s"],
    ),
    (
        "disorder_httpmod",
        "Disorder + Split + TLS Record",
        ["-s", "1", "-d", "3+s", "-M", "h,d", "-r", "1+s"],
    ),
    (
        "fake_ttl4_split",
        "Fake TTL=4 (до Goodline GGC) + Split",
        ["-f", "-1", "-t", "4", "-s", "1+s", "-r", "1+s"],
    ),
    (
        "oob_sni_split",
        "OOB + SNI Split",
        ["-o", "1", "-s", "1+s"],
    ),
]

_DNS_CACHE: dict[str, tuple[list[str], float]] = {}
_DNS_LOCK = threading.Lock()


def log(msg: str) -> None:
    try:
        ts = time.strftime("%H:%M:%S")
        with open(LOG_FILE, "a", encoding="utf-8") as f:
            f.write(f"[{ts}] {msg}\n")
    except OSError:
        pass


def load_domains() -> list[str]:
    if not HOSTLIST.exists():
        return ["youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be", "youtubei.googleapis.com"]
    out: list[str] = []
    for line in HOSTLIST.read_text(encoding="utf-8").splitlines():
        d = line.strip().lower()
        if d and not d.startswith("#"):
            out.append(d)
    return out


def _query_udp_a_all(host: str, dns_server: str, timeout: float = 1.5) -> list[str]:
    labels = [p.encode("ascii") for p in host.strip(".").split(".") if p]
    if not labels:
        return []
    qname = b"".join(bytes([len(lbl)]) + lbl for lbl in labels) + b"\x00"
    txid = os.urandom(2)
    packet = txid + b"\x01\x00\x00\x01\x00\x00\x00\x00\x00\x00" + qname + b"\x00\x01\x00\x01"
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.settimeout(timeout)
            sock.sendto(packet, (dns_server, 53))
            resp, _ = sock.recvfrom(1024)
    except OSError:
        return []

    if len(resp) < 12 or resp[:2] != txid:
        return []
    ancount = struct.unpack("!H", resp[6:8])[0]
    if ancount == 0:
        return []

    idx = 12
    while idx < len(resp):
        ln = resp[idx]
        idx += 1
        if ln == 0:
            break
        if (ln & 0xC0) == 0xC0:
            idx += 1
            break
        idx += ln
    idx += 4

    ips: list[str] = []
    for _ in range(ancount):
        if idx >= len(resp):
            break
        if (resp[idx] & 0xC0) == 0xC0:
            idx += 2
        else:
            while idx < len(resp) and resp[idx] != 0:
                idx += 1 + resp[idx]
            idx += 1
        if idx + 10 > len(resp):
            break
        rtype, _rclass, _ttl, rdlen = struct.unpack("!HHIH", resp[idx : idx + 10])
        idx += 10
        if rtype == 1 and rdlen == 4 and idx + 4 <= len(resp):
            ips.append(socket.inet_ntoa(resp[idx : idx + 4]))
        idx += rdlen
    return ips


def resolve_ipv4_list(host: str) -> list[str]:
    try:
        socket.inet_aton(host)
        return [host]
    except OSError:
        pass

    now = time.monotonic()
    with _DNS_LOCK:
        cached = _DNS_CACHE.get(host)
        if cached and cached[1] > now:
            return cached[0]

    ips = _query_udp_a_all(host, "8.8.8.8") or _query_udp_a_all(host, "1.1.1.1")
    if not ips:
        ips = [socket.gethostbyname(host)]

    with _DNS_LOCK:
        _DNS_CACHE[host] = (ips, now + 180.0)
    return ips


def pick_free_port(preferred: int) -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        try:
            s.bind(("127.0.0.1", preferred))
            return preferred
        except OSError:
            s.bind(("127.0.0.1", 0))
            return int(s.getsockname()[1])


def wait_port(host: str, port: int, timeout: float = 4.0) -> bool:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            with socket.create_connection((host, port), timeout=0.4):
                return True
        except OSError:
            time.sleep(0.1)
    return False


def open_via_socks5(socks_port: int, target_ip: str, target_port: int, timeout: float = 4.0) -> socket.socket:
    sock = socket.create_connection(("127.0.0.1", socks_port), timeout=timeout)
    sock.settimeout(timeout)
    sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    sock.sendall(b"\x05\x01\x00")
    if sock.recv(2) != b"\x05\x00":
        sock.close()
        raise ConnectionError("SOCKS5 greeting failed")
    req = b"\x05\x01\x00\x01" + socket.inet_aton(target_ip) + target_port.to_bytes(2, "big")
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
    sock.settimeout(None)
    return sock


def probe_target_via_socks(socks_port: int, label: str, host: str, timeout: float = 3.2) -> dict[str, Any]:
    t0 = time.perf_counter()
    try:
        ips = resolve_ipv4_list(host)
        sock = open_via_socks5(socks_port, ips[0], 443, timeout=timeout)
        ctx = ssl.create_default_context()
        ctx.check_hostname = False
        ctx.verify_mode = ssl.CERT_NONE
        sock.settimeout(timeout)
        with ctx.wrap_socket(sock, server_hostname=host) as ss:
            ver = ss.version() or "TLS"
        ms = int((time.perf_counter() - t0) * 1000)
        return {"label": label, "host": host, "ok": True, "ms": ms, "detail": ver}
    except Exception as exc:
        ms = int((time.perf_counter() - t0) * 1000)
        return {"label": label, "host": host, "ok": False, "ms": ms, "detail": str(exc)}


def run_parallel_probes(socks_port: int, timeout: float = 3.2) -> list[dict[str, Any]]:
    with concurrent.futures.ThreadPoolExecutor(max_workers=len(TEST_TARGETS)) as pool:
        futs = [pool.submit(probe_target_via_socks, socks_port, lbl, host, timeout) for lbl, host in TEST_TARGETS]
        return [f.result() for f in futs]


def relay_bidirectional(a: socket.socket, b: socket.socket) -> None:
    sockets = [a, b]
    try:
        while True:
            readable, _, exceptional = select.select(sockets, [], sockets, 60.0)
            if exceptional or not readable:
                break
            for s in readable:
                other = b if s is a else a
                data = s.recv(65536)
                if not data:
                    return
                other.sendall(data)
    except OSError:
        pass


class ThreadingHttpProxy(socketserver.ThreadingMixIn, http.server.HTTPServer):
    daemon_threads = True
    allow_reuse_address = True


def make_proxy_handler(socks_port_getter: Any) -> type[http.server.BaseHTTPRequestHandler]:
    class ConnectProxyHandler(http.server.BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        rbufsize = 0

        def do_CONNECT(self) -> None:  # noqa: N802
            self.close_connection = True
            host_port = self.path.strip()
            if ":" in host_port:
                host, port_s = host_port.rsplit(":", 1)
                port = int(port_s)
            else:
                host, port = host_port, 443

            socks_port = socks_port_getter()
            if not socks_port:
                self.send_error(503, "ByeDPI engine not running")
                return

            remote = None
            last_exc: Exception | None = None
            try:
                ips = resolve_ipv4_list(host)
                for ip in ips[:3]:
                    try:
                        remote = open_via_socks5(socks_port, ip, port, timeout=4.0)
                        break
                    except Exception as exc:
                        last_exc = exc
                if remote is None:
                    raise last_exc or ConnectionError("No reachable IP")
            except Exception as exc:
                try:
                    self.send_error(502, f"Proxy error: {exc}")
                except OSError:
                    pass
                return

            try:
                self.send_response_only(200, "Connection Established")
                self.end_headers()
                self.connection.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                relay_bidirectional(self.connection, remote)
            except OSError:
                pass
            finally:
                try:
                    remote.close()
                except OSError:
                    pass

        def log_message(self, format: str, *args: object) -> None:
            return

    return ConnectProxyHandler


class NativeService:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.ciadpi_proc: subprocess.Popen[bytes] | None = None
        self.socks_port: int | None = None
        self.http_proxy: ThreadingHttpProxy | None = None
        self.proxy_port: int | None = None
        self.strategy_id: str | None = None
        self.strategy_title: str | None = None
        self.last_probes: list[dict[str, Any]] = []

    def _spawn_ciadpi(self, port: int, extra_args: list[str]) -> subprocess.Popen[bytes]:
        if not CIADPI_EXE.exists():
            raise FileNotFoundError(f"ciadpi.exe not found at {CIADPI_EXE}")
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
        return subprocess.Popen(
            [str(CIADPI_EXE), "-i", "127.0.0.1", "-p", str(port), *extra_args],
            cwd=str(CIADPI_EXE.parent),
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=flags,
        )

    def _stop_ciadpi(self) -> None:
        if self.ciadpi_proc is not None:
            if self.ciadpi_proc.poll() is None:
                self.ciadpi_proc.terminate()
                try:
                    self.ciadpi_proc.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    self.ciadpi_proc.kill()
            self.ciadpi_proc = None
        self.socks_port = None

    def _ensure_http_proxy(self) -> int:
        if self.http_proxy is not None and self.proxy_port is not None:
            return self.proxy_port
        port = pick_free_port(18081)
        handler = make_proxy_handler(lambda: self.socks_port)
        srv = ThreadingHttpProxy(("127.0.0.1", port), handler)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        self.http_proxy = srv
        self.proxy_port = port
        return port

    def stop_all(self) -> dict[str, Any]:
        with self.lock:
            self._stop_ciadpi()
            if self.http_proxy is not None:
                try:
                    self.http_proxy.shutdown()
                    self.http_proxy.server_close()
                except OSError:
                    pass
                self.http_proxy = None
                self.proxy_port = None
            return {"ok": True, "running": False}

    def _evaluate_strategy(self, extra_args: list[str]) -> tuple[list[dict[str, Any]], tuple[int, int, int]]:
        test_port = pick_free_port(18083)
        proc = self._spawn_ciadpi(test_port, extra_args)
        try:
            if not wait_port("127.0.0.1", test_port, timeout=3.0):
                return [], (0, 0, -999999)
            probes = run_parallel_probes(test_port, timeout=3.2)
            # Warm-up pass if first attempt triggered ciadpi -A auto rotation
            if any(not p["ok"] for p in probes) and "-A" in extra_args:
                probes = run_parallel_probes(test_port, timeout=3.2)
            passed = sum(1 for p in probes if p["ok"])
            ggc_ok = sum(1 for p in probes if p["ok"] and "sn-xapbiu" in p["host"])
            total_ms = sum(p["ms"] for p in probes if p["ok"])
            return probes, (passed, ggc_ok, -total_ms)
        finally:
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    proc.kill()

    def start(self, force_retune: bool = False) -> dict[str, Any]:
        with self.lock:
            self._stop_ciadpi()

            ordered = list(STRATEGIES)
            if not force_retune and SAVED_STRATEGY_FILE.exists():
                try:
                    saved = json.loads(SAVED_STRATEGY_FILE.read_text(encoding="utf-8"))
                    sid = saved.get("id")
                    ordered.sort(key=lambda s: 0 if s[0] == sid else 1)
                except Exception:
                    pass

            best_tuple: tuple[str, str, list[str]] | None = None
            best_probes: list[dict[str, Any]] = []
            best_score = (-1, -1, -999999)

            for sid, title, sargs in ordered:
                log(f"Testing strategy: {sid}")
                probes, score = self._evaluate_strategy(sargs)
                log(f"Result {sid}: score={score}")
                if score > best_score:
                    best_score = score
                    best_tuple = (sid, title, sargs)
                    best_probes = probes
                # Fast-path on normal start if saved/primary strategy passes all 6 targets
                if not force_retune and score[0] == len(TEST_TARGETS):
                    break

            if best_tuple is None:
                return {"ok": False, "error": "Не удалось запустить ciadpi.exe"}

            sid, title, sargs = best_tuple
            socks_port = pick_free_port(18082)
            self.ciadpi_proc = self._spawn_ciadpi(socks_port, sargs)
            if not wait_port("127.0.0.1", socks_port, timeout=4.0):
                self._stop_ciadpi()
                return {"ok": False, "error": f"ciadpi.exe не открыл порт {socks_port}"}

            self.socks_port = socks_port
            proxy_port = self._ensure_http_proxy()
            self.strategy_id = sid
            self.strategy_title = title
            self.last_probes = best_probes

            try:
                SAVED_STRATEGY_FILE.write_text(
                    json.dumps({"id": sid, "title": title, "score": best_score}, indent=2, ensure_ascii=False),
                    encoding="utf-8",
                )
            except OSError:
                pass

            return {
                "ok": True,
                "running": True,
                "proxyPort": proxy_port,
                "socksPort": socks_port,
                "strategyId": sid,
                "strategyTitle": title,
                "probes": best_probes,
                "domains": load_domains(),
            }

    def check_status(self) -> dict[str, Any]:
        with self.lock:
            alive = self.ciadpi_proc is not None and self.ciadpi_proc.poll() is None
            if not alive or self.socks_port is None:
                return {"ok": True, "running": False, "probes": []}
            probes = run_parallel_probes(self.socks_port, timeout=3.2)
            self.last_probes = probes
            return {
                "ok": True,
                "running": True,
                "proxyPort": self.proxy_port,
                "socksPort": self.socks_port,
                "strategyId": self.strategy_id,
                "strategyTitle": self.strategy_title,
                "probes": probes,
                "domains": load_domains(),
            }


def read_message() -> dict[str, Any] | None:
    raw_len = sys.stdin.buffer.read(4)
    if len(raw_len) < 4:
        return None
    msg_len = struct.unpack("<I", raw_len)[0]
    if msg_len == 0:
        return {}
    raw_data = sys.stdin.buffer.read(msg_len)
    if len(raw_data) < msg_len:
        return None
    return json.loads(raw_data.decode("utf-8"))


def write_message(payload: dict[str, Any]) -> None:
    encoded = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    sys.stdout.buffer.write(struct.pack("<I", len(encoded)))
    sys.stdout.buffer.write(encoded)
    sys.stdout.buffer.flush()


def main() -> int:
    service = NativeService()
    log("Native host started")
    try:
        while True:
            msg = read_message()
            if msg is None:
                log("stdin EOF -> stopping")
                break
            req_id = msg.get("reqId")
            action = msg.get("action")
            try:
                if action == "start":
                    resp = service.start(force_retune=False)
                elif action == "retune":
                    resp = service.start(force_retune=True)
                elif action == "stop":
                    resp = service.stop_all()
                elif action == "check":
                    resp = service.check_status()
                elif action == "ping":
                    alive = service.ciadpi_proc is not None and service.ciadpi_proc.poll() is None
                    resp = {
                        "ok": True,
                        "pong": True,
                        "running": alive,
                        "proxyPort": service.proxy_port,
                        "strategyId": service.strategy_id,
                        "strategyTitle": service.strategy_title,
                    }
                else:
                    resp = {"ok": False, "error": f"Unknown action: {action}"}
            except Exception as exc:
                log(f"Action {action} error: {exc}")
                resp = {"ok": False, "error": str(exc)}

            if req_id is not None:
                resp["reqId"] = req_id
            write_message(resp)
    finally:
        service.stop_all()
        log("Native host exited cleanly")
    return 0


if __name__ == "__main__":
    sys.exit(main())
