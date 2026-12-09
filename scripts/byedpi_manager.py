"""Run ByeDPI (ciadpi.exe) + DoH/8.8.8.8-backed HTTP CONNECT proxy + PAC server for YouTube."""

from __future__ import annotations

import argparse
import ctypes
import http.server
import os
import select
import shutil
import signal
import socket
import socketserver
import struct
import subprocess
import sys
import threading
import time
import urllib.request
import winreg
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CIADPI_EXE = ROOT / "byedpi" / "ciadpi.exe"
HOSTLIST = ROOT / "lists" / "youtube_domains.txt"

SOCKS_HOST = "127.0.0.1"
SOCKS_PORT = 1080
PROXY_HOST = "127.0.0.1"
PROXY_PORT = 18081
PAC_HOST = "127.0.0.1"
PAC_PORT = 18080

INET_SETTINGS_KEY = r"Software\Microsoft\Windows\CurrentVersion\Internet Settings"
INTERNET_OPTION_SETTINGS_CHANGED = 39
INTERNET_OPTION_REFRESH = 37

_DNS_CACHE: dict[str, tuple[str, float]] = {}
_DNS_LOCK = threading.Lock()


def resolve_ipv4_reliable(host: str) -> str:
    """Resolve IPv4 via cache -> UDP 8.8.8.8/1.1.1.1 -> system DNS, bypassing broken IPv6 router DNS."""
    try:
        socket.inet_aton(host)
        return host
    except OSError:
        pass

    now = time.monotonic()
    with _DNS_LOCK:
        cached = _DNS_CACHE.get(host)
        if cached and cached[1] > now:
            return cached[0]

    ip = _query_udp_a(host, "8.8.8.8") or _query_udp_a(host, "1.1.1.1")
    if not ip:
        ip = socket.gethostbyname(host)

    with _DNS_LOCK:
        _DNS_CACHE[host] = (ip, now + 180.0)
    return ip


def _query_udp_a(host: str, dns_server: str, timeout: float = 1.5) -> str | None:
    """Minimal RFC1035 UDP A-record query so NXDOMAIN from router IPv6 DNS never breaks YouTube."""
    labels = [p.encode("ascii") for p in host.strip(".").split(".") if p]
    if not labels:
        return None
    qname = b"".join(bytes([len(lbl)]) + lbl for lbl in labels) + b"\x00"
    txid = os.urandom(2)
    packet = txid + b"\x01\x00\x00\x01\x00\x00\x00\x00\x00\x00" + qname + b"\x00\x01\x00\x01"
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.settimeout(timeout)
            sock.sendto(packet, (dns_server, 53))
            resp, _ = sock.recvfrom(1024)
    except OSError:
        return None

    if len(resp) < 12 or resp[:2] != txid:
        return None
    ancount = struct.unpack("!H", resp[6:8])[0]
    if ancount == 0:
        return None

    # Skip header (12 bytes) + question section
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
    idx += 4  # QTYPE + QCLASS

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
            return socket.inet_ntoa(resp[idx : idx + 4])
        idx += rdlen
    return None


def open_via_ciadpi(target_ip: str, target_port: int, timeout: float = 8.0) -> socket.socket:
    """Connect to target IPv4:port through local ciadpi SOCKS5."""
    sock = socket.create_connection((SOCKS_HOST, SOCKS_PORT), timeout=timeout)
    sock.settimeout(timeout)
    sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    sock.sendall(b"\x05\x01\x00")
    if sock.recv(2) != b"\x05\x00":
        sock.close()
        raise ConnectionError("SOCKS5 greeting failed")

    ip_bytes = socket.inet_aton(target_ip)
    req = b"\x05\x01\x00\x01" + ip_bytes + target_port.to_bytes(2, "big")
    sock.sendall(req)
    rep = sock.recv(4)
    if len(rep) < 4 or rep[1] != 0:
        sock.close()
        raise ConnectionError(f"SOCKS5 connect failed: {rep!r}")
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


def relay_bidirectional(a: socket.socket, b: socket.socket) -> None:
    """Relay bytes between two sockets until either closes."""
    sockets = [a, b]
    try:
        while sockets:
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

        try:
            target_ip = resolve_ipv4_reliable(host)
            remote = open_via_ciadpi(target_ip, port)
        except Exception as exc:
            try:
                self.send_error(502, f"Proxy connect error: {exc}")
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


def load_domains() -> list[str]:
    if not HOSTLIST.exists():
        return ["youtube.com", "googlevideo.com", "ytimg.com", "ggpht.com", "youtu.be"]
    domains: list[str] = []
    for line in HOSTLIST.read_text(encoding="utf-8").splitlines():
        d = line.strip().lower()
        if d and not d.startswith("#"):
            domains.append(d)
    return domains


def build_pac_script(domains: list[str]) -> bytes:
    checks = [f'dnsDomainIs(h, ".{d}") || h === "{d}"' for d in domains]
    condition = " ||\n        ".join(checks)
    pac = f"""function FindProxyForURL(url, host) {{
    var h = host.toLowerCase();
    if (
        {condition}
    ) {{
        return "PROXY {PROXY_HOST}:{PROXY_PORT}; SOCKS5 {SOCKS_HOST}:{SOCKS_PORT}; DIRECT";
    }}
    return "DIRECT";
}}
"""
    return pac.encode("utf-8")


class PacHandler(http.server.BaseHTTPRequestHandler):
    pac_bytes: bytes = b""

    def do_GET(self) -> None:  # noqa: N802
        if self.path.split("?", 1)[0] in ("/proxy.pac", "/"):
            self.send_response(200)
            self.send_header("Content-Type", "application/x-ns-proxy-autoconfig")
            self.send_header("Content-Length", str(len(self.pac_bytes)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(self.pac_bytes)
        else:
            self.send_error(404)

    def log_message(self, format: str, *args: object) -> None:
        return


def notify_wininet() -> None:
    try:
        wininet = ctypes.windll.wininet
        wininet.InternetSetOptionW(0, INTERNET_OPTION_SETTINGS_CHANGED, 0, 0)
        wininet.InternetSetOptionW(0, INTERNET_OPTION_REFRESH, 0, 0)
    except Exception:
        pass


def get_current_autoconfig() -> str | None:
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, INET_SETTINGS_KEY, 0, winreg.KEY_READ) as key:
            val, _ = winreg.QueryValueEx(key, "AutoConfigURL")
            return str(val)
    except FileNotFoundError:
        return None


def set_autoconfig(url: str | None) -> None:
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, INET_SETTINGS_KEY, 0, winreg.KEY_SET_VALUE) as key:
        if url is None:
            try:
                winreg.DeleteValue(key, "AutoConfigURL")
            except FileNotFoundError:
                pass
        else:
            winreg.SetValueEx(key, "AutoConfigURL", 0, winreg.REG_SZ, url)
    notify_wininet()


def find_browser() -> Path | None:
    candidates = [
        Path(os.environ.get("ProgramFiles", "")) / "Google/Chrome/Application/chrome.exe",
        Path(os.environ.get("ProgramFiles(x86)", "")) / "Google/Chrome/Application/chrome.exe",
        Path(os.environ.get("LocalAppData", "")) / "Google/Chrome/Application/chrome.exe",
        Path(os.environ.get("ProgramFiles(x86)", "")) / "Microsoft/Edge/Application/msedge.exe",
        Path(os.environ.get("ProgramFiles", "")) / "Microsoft/Edge/Application/msedge.exe",
        Path(os.environ.get("LocalAppData", "")) / "Yandex/YandexBrowser/Application/browser.exe",
    ]
    for c in candidates:
        if c.exists():
            return c
    for name in ("chrome.exe", "msedge.exe"):
        found = shutil.which(name)
        if found:
            return Path(found)
    return None


def wait_for_port(host: str, port: int, timeout: float = 5.0) -> bool:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            with socket.create_connection((host, port), timeout=0.5):
                return True
        except OSError:
            time.sleep(0.15)
    return False


def start_ciadpi() -> subprocess.Popen[bytes]:
    if not CIADPI_EXE.exists():
        raise FileNotFoundError(f"Missing {CIADPI_EXE}")
    # Multi-tier auto-fallback per IP (-T 1 for fast 1s failover):
    # 1) TLS record split + SNI split (works even on 6-hop Goodline GGC)
    # 2) Split + disorder + HTTP mod
    # 3) Fake TTL=4 (expires before 6-hop Goodline GGC) + split
    # 4) OOB + split
    args = [
        str(CIADPI_EXE),
        "-i", SOCKS_HOST,
        "-p", str(SOCKS_PORT),
        "-T", "1",
        "-u", "600",
        "-L", "3",
        "-s", "1+s", "-r", "1+s", "-A", "t,r,s",
        "-s", "1", "-d", "3+s", "-M", "h,d", "-A", "t,r,s",
        "-f", "-1", "-t", "4", "-s", "1+s", "-A", "t,r,s",
        "-o", "1", "-s", "1+s", "-A", "t,r,s",
    ]
    flags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    return subprocess.Popen(args, cwd=str(CIADPI_EXE.parent), creationflags=flags)


def main() -> int:
    parser = argparse.ArgumentParser(description="ByeDPI + 8.8.8.8-DNS HTTP CONNECT + YouTube PAC manager")
    parser.add_argument("--mode", choices=("windows", "browser", "socks-only"), default="windows")
    args = parser.parse_args()

    PacHandler.pac_bytes = build_pac_script(load_domains())
    pac_server = http.server.ThreadingHTTPServer((PAC_HOST, PAC_PORT), PacHandler)
    threading.Thread(target=pac_server.serve_forever, daemon=True).start()

    http_proxy = ThreadingHttpProxy((PROXY_HOST, PROXY_PORT), ConnectProxyHandler)
    threading.Thread(target=http_proxy.serve_forever, daemon=True).start()

    ciadpi_proc = start_ciadpi()
    if not wait_for_port(SOCKS_HOST, SOCKS_PORT, timeout=5.0):
        print("[ERROR] ciadpi.exe failed to open SOCKS5 port 1080.")
        ciadpi_proc.terminate()
        pac_server.shutdown()
        http_proxy.shutdown()
        return 1

    pac_url = f"http://{PAC_HOST}:{PAC_PORT}/proxy.pac"
    print(f"[OK] ByeDPI SOCKS5 listening on {SOCKS_HOST}:{SOCKS_PORT}")
    print(f"[OK] HTTP CONNECT + 8.8.8.8 DNS proxy listening on {PROXY_HOST}:{PROXY_PORT}")
    print(f"[OK] PAC server listening on {pac_url}")

    prev_autoconfig: str | None = None
    changed_registry = False
    stop_event = threading.Event()

    def cleanup() -> None:
        stop_event.set()
        if changed_registry:
            print("\nRestoring Windows proxy settings...")
            set_autoconfig(prev_autoconfig)
        if ciadpi_proc.poll() is None:
            ciadpi_proc.terminate()
            try:
                ciadpi_proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                ciadpi_proc.kill()
        pac_server.shutdown()
        http_proxy.shutdown()

    ctrl_handler_type = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_uint)

    def _on_console_ctrl(ctrl_type: int) -> bool:
        if ctrl_type in (0, 1, 2):
            stop_event.set()
            if changed_registry:
                set_autoconfig(prev_autoconfig)
            if ciadpi_proc.poll() is None:
                ciadpi_proc.kill()
            return True
        return False

    _ctrl_cb = ctrl_handler_type(_on_console_ctrl)
    try:
        ctypes.windll.kernel32.SetConsoleCtrlHandler(_ctrl_cb, True)
    except Exception:
        pass

    signal.signal(signal.SIGINT, lambda *_: stop_event.set())
    signal.signal(signal.SIGTERM, lambda *_: stop_event.set())

    try:
        if args.mode == "windows":
            prev_autoconfig = get_current_autoconfig()
            if prev_autoconfig == pac_url:
                prev_autoconfig = None
            set_autoconfig(pac_url)
            changed_registry = True
            print("[OK] Windows AutoConfigURL enabled for YouTube domains only.")
            print("Open YouTube in your browser. Press Ctrl+C (or close window) to stop and restore.")
        elif args.mode == "browser":
            browser = find_browser()
            if browser is None:
                print("[WARN] Chrome/Edge not found automatically. Configure browser PAC to:", pac_url)
            else:
                profile_dir = ROOT / "byedpi" / "browser_profile"
                profile_dir.mkdir(parents=True, exist_ok=True)
                print(f"[OK] Launching {browser.name} with isolated PAC + QUIC disabled...")
                subprocess.Popen([
                    str(browser),
                    f"--proxy-pac-url={pac_url}",
                    "--disable-quic",
                    f"--user-data-dir={profile_dir}",
                    "https://www.youtube.com",
                ])
        while not stop_event.is_set() and ciadpi_proc.poll() is None:
            time.sleep(0.3)
        if not stop_event.is_set() and ciadpi_proc.poll() is not None:
            print("[WARN] ciadpi.exe exited unexpectedly.")
            return 1
        return 0
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
