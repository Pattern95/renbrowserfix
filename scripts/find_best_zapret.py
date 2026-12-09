"""Stop old winws, test Goodline-tailored Zapret strategies, and save the best one."""

from __future__ import annotations

import ctypes
import json
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "scripts"))

from goodline_common import ProbeResult, print_suite, probe_youtube_http, run_suite

ZAPRET_DIR = ROOT / "zapret"
WINWS_EXE = ZAPRET_DIR / "bin" / "winws.exe"
HOSTLIST = ROOT / "lists" / "youtube_domains.txt"
GGC_IPSET = ROOT / "lists" / "goodline_ggc_ips.txt"
FAKE_TLS = ZAPRET_DIR / "files" / "fake" / "tls_clienthello_www_google_com.bin"
FAKE_QUIC = ZAPRET_DIR / "files" / "fake" / "quic_initial_www_google_com.bin"
BEST_ARGS_FILE = ZAPRET_DIR / "best_args.txt"
BEST_JSON_FILE = ZAPRET_DIR / "best_strategy.json"


def is_admin() -> bool:
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def stop_existing_zapret() -> None:
    """Stop any running winws.exe and WinDivert driver so tests are clean."""
    for proc in ("winws.exe", "winws_test.exe"):
        subprocess.run(["taskkill", "/F", "/IM", proc], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(0.4)
    for svc in ("WinDivert", "WinDivert14", "zapret"):
        subprocess.run(["sc", "stop", svc], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        subprocess.run(["sc", "delete", svc], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(0.5)


def build_strategies() -> list[tuple[str, list[str]]]:
    """Return Goodline-tuned Zapret strategies (ordered from safest for 6-hop GGC)."""
    hl = str(HOSTLIST)
    ggc = str(GGC_IPSET)
    ftls = str(FAKE_TLS)
    fquic = str(FAKE_QUIC)
    quic_rule = [
        "--new",
        "--filter-udp=443",
        f"--hostlist={hl}",
        f"--ipset-exclude={ggc}",
        "--dpi-desync=fake",
        "--dpi-desync-repeats=6",
        f"--dpi-desync-fake-quic={fquic}",
    ]

    return [
        (
            "split_profile_ggc_multisplit_ext_fake_badseq",
            [
                "--filter-tcp=443",
                f"--ipset={ggc}",
                "--dpi-desync=multisplit",
                "--dpi-desync-split-pos=1,sniext+1",
                "--new",
                "--filter-tcp=443",
                f"--hostlist={hl}",
                f"--ipset-exclude={ggc}",
                "--dpi-desync=fake,multisplit",
                "--dpi-desync-split-seqovl=681",
                "--dpi-desync-split-pos=1",
                "--dpi-desync-fooling=badseq",
                "--dpi-desync-repeats=6",
                f"--dpi-desync-fake-tls={ftls}",
                f"--dpi-desync-split-seqovl-pattern={ftls}",
                *quic_rule,
            ],
        ),
        (
            "split_profile_ggc_direct_ext_fake_badseq",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                f"--ipset-exclude={ggc}",
                "--dpi-desync=fake,multisplit",
                "--dpi-desync-split-seqovl=681",
                "--dpi-desync-split-pos=1",
                "--dpi-desync-fooling=badseq",
                "--dpi-desync-repeats=6",
                f"--dpi-desync-fake-tls={ftls}",
                f"--dpi-desync-split-seqovl-pattern={ftls}",
                *quic_rule,
            ],
        ),
        (
            "pure_multisplit_seqovl_all",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=multisplit",
                "--dpi-desync-split-seqovl=681",
                "--dpi-desync-split-pos=1",
                f"--dpi-desync-split-seqovl-pattern={ftls}",
                *quic_rule,
            ],
        ),
        (
            "fake_multisplit_ttl3_before_ggc",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=fake,multisplit",
                "--dpi-desync-split-pos=1,sniext+1",
                "--dpi-desync-ttl=3",
                "--dpi-desync-repeats=4",
                f"--dpi-desync-fake-tls={ftls}",
                *quic_rule,
            ],
        ),
        (
            "fake_multisplit_ttl4_before_ggc",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=fake,multisplit",
                "--dpi-desync-split-pos=1,sniext+1",
                "--dpi-desync-ttl=4",
                "--dpi-desync-repeats=4",
                f"--dpi-desync-fake-tls={ftls}",
                *quic_rule,
            ],
        ),
        (
            "fake_multisplit_autottl_badseq",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=fake,multisplit",
                "--dpi-desync-split-pos=1,sniext+1",
                "--dpi-desync-autottl=2:3-5",
                "--dpi-desync-fooling=badseq",
                "--dpi-desync-repeats=6",
                f"--dpi-desync-fake-tls={ftls}",
                *quic_rule,
            ],
        ),
        (
            "fakedsplit_ts_badseq",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=fake,fakedsplit",
                "--dpi-desync-split-pos=1,sniext+1",
                "--dpi-desync-fooling=ts,badseq",
                "--dpi-desync-repeats=6",
                f"--dpi-desync-fake-tls={ftls}",
                *quic_rule,
            ],
        ),
        (
            "disorder2_sniext",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=disorder2",
                "--dpi-desync-split-pos=1,sniext+1",
                *quic_rule,
            ],
        ),
        (
            "fake_badsum_split2",
            [
                "--filter-tcp=443",
                f"--hostlist={hl}",
                "--dpi-desync=fake,split2",
                "--dpi-desync-split-pos=2,sniext+1",
                "--dpi-desync-fooling=badsum",
                "--dpi-desync-repeats=4",
                f"--dpi-desync-fake-tls={ftls}",
                *quic_rule,
            ],
        ),
    ]


def score_results(results: list[ProbeResult], http_ok: bool) -> tuple[int, int, int]:
    """Higher tuple is better: (passed_count, ggc_passed_count, -total_ms)."""
    passed = sum(1 for r in results if r.ok) + (1 if http_ok else 0)
    ggc_passed = sum(1 for r in results if r.ok and "sn-xapbiu" in r.host)
    total_ms = sum(r.elapsed_ms for r in results if r.ok)
    return (passed, ggc_passed, -total_ms)


def main() -> int:
    if not is_admin():
        print("[ERROR] Run this script as Administrator (WinDivert requires Admin).")
        return 1
    if not WINWS_EXE.exists():
        print(f"[ERROR] {WINWS_EXE} not found. Run setup_zapret.py first.")
        return 1

    print("Stopping any running winws.exe / WinDivert...")
    stop_existing_zapret()

    print("\n=== Baseline (NO winws.exe running) ===")
    base_res = run_suite(timeout=3.0)
    base_ok, base_total = print_suite(base_res)
    http_ok, http_info = probe_youtube_http()
    print(f"  [{'OK  ' if http_ok else 'FAIL'}] HTTP check        -> {http_info}")

    best_name: str | None = None
    best_args: list[str] = []
    best_score = (-1, -1, -999999)

    for name, args in build_strategies():
        print(f"\n=== Testing strategy: {name} ===")
        proc = subprocess.Popen(
            [str(WINWS_EXE), *args],
            cwd=str(ROOT),
            stdout=subprocess.DEVNULL,
            stderr=subprocess.PIPE,
        )
        time.sleep(0.8)
        if proc.poll() is not None:
            err = proc.stderr.read().decode(errors="ignore").strip() if proc.stderr else ""
            print(f"  [SKIP] winws exited early: {err}")
            continue

        try:
            res = run_suite(timeout=3.0)
            ok_cnt, tot_cnt = print_suite(res)
            h_ok, h_info = probe_youtube_http()
            print(f"  [{'OK  ' if h_ok else 'FAIL'}] HTTP check        -> {h_info}")
            sc = score_results(res, h_ok)
            print(f"  Score: {ok_cnt}/{tot_cnt} TLS + HTTP={'OK' if h_ok else 'FAIL'}")
            if sc > best_score:
                best_score = sc
                best_name = name
                best_args = args
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.kill()
            time.sleep(0.4)

    if best_name is None:
        print("\n[ERROR] No strategy could start winws.exe cleanly.")
        return 1

    # Save relative paths for portable .bat invocation from ROOT
    rel_args = [
        a.replace(str(ROOT) + "\\", "").replace(str(ROOT), ".")
        for a in best_args
    ]
    BEST_ARGS_FILE.write_text(" ".join(f'"{a}"' if " " in a else a for a in rel_args), encoding="utf-8")
    BEST_JSON_FILE.write_text(
        json.dumps(
            {
                "strategy": best_name,
                "score": best_score,
                "args": rel_args,
                "baseline_passed": f"{base_ok}/{base_total}",
            },
            indent=2,
            ensure_ascii=False,
        ),
        encoding="utf-8",
    )

    print(f"\n[DONE] Best strategy for Goodline: {best_name} (score={best_score})")
    print(f"Saved to: {BEST_ARGS_FILE}")
    if best_score[1] == 0:
        print("\n[NOTE] Goodline local GGC (95.181.16.140-143) failed TLS across all strategies.")
        print("If YouTube still stalls in browser, disable QUIC or use the Backup ByeDPI Proxy (3_Start_Backup_Proxy.bat).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
