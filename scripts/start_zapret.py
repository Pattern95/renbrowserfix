"""Launch Zapret (winws.exe) with the best detected Goodline strategy."""

from __future__ import annotations

import ctypes
import json
import signal
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ZAPRET_DIR = ROOT / "zapret"
WINWS_EXE = ZAPRET_DIR / "bin" / "winws.exe"
BEST_JSON = ZAPRET_DIR / "best_strategy.json"


def is_admin() -> bool:
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def stop_existing() -> None:
    for proc in ("winws.exe", "winws_test.exe"):
        subprocess.run(["taskkill", "/F", "/IM", proc], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(0.3)


def default_goodline_args() -> list[str]:
    return [
        "--filter-tcp=443",
        r"--ipset=lists\goodline_ggc_ips.txt",
        "--dpi-desync=multisplit",
        "--dpi-desync-split-pos=1,sniext+1",
        "--new",
        "--filter-tcp=443",
        r"--hostlist=lists\youtube_domains.txt",
        r"--ipset-exclude=lists\goodline_ggc_ips.txt",
        "--dpi-desync=fake,multisplit",
        "--dpi-desync-split-seqovl=681",
        "--dpi-desync-split-pos=1",
        "--dpi-desync-fooling=badseq",
        "--dpi-desync-repeats=6",
        r"--dpi-desync-fake-tls=zapret\files\fake\tls_clienthello_www_google_com.bin",
        r"--dpi-desync-split-seqovl-pattern=zapret\files\fake\tls_clienthello_www_google_com.bin",
        "--new",
        "--filter-udp=443",
        r"--hostlist=lists\youtube_domains.txt",
        r"--ipset-exclude=lists\goodline_ggc_ips.txt",
        "--dpi-desync=fake",
        "--dpi-desync-repeats=6",
        r"--dpi-desync-fake-quic=zapret\files\fake\quic_initial_www_google_com.bin",
    ]


def main() -> int:
    if not is_admin():
        print("[ERROR] Administrator privileges required for Zapret (WinDivert).")
        return 1
    if not WINWS_EXE.exists():
        print(f"[ERROR] {WINWS_EXE} not found. Run 1_Setup_And_Find_Best_Zapret.bat first.")
        return 1

    strategy_name = "default_goodline_split_profile"
    args = default_goodline_args()
    if BEST_JSON.exists():
        data = json.loads(BEST_JSON.read_text(encoding="utf-8"))
        strategy_name = data.get("strategy", strategy_name)
        args = data.get("args", args)

    stop_existing()
    print(f"[OK] Starting Zapret (winws.exe) with strategy: {strategy_name}")
    print("Keep this window open while using YouTube. Press Ctrl+C to stop.")

    proc = subprocess.Popen([str(WINWS_EXE), *args], cwd=str(ROOT))
    signal.signal(signal.SIGINT, lambda *_: sys.exit(0))
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(0))
    try:
        return proc.wait()
    except SystemExit:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.kill()
        return 0


if __name__ == "__main__":
    sys.exit(main())
