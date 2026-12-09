"""Download, SHA256-verify, and extract official bol-van/zapret Windows binaries."""

from __future__ import annotations

import hashlib
import os
import shutil
import sys
import urllib.request
import zipfile
from pathlib import Path

ZAPRET_VERSION = "v72.13"
BASE_URL = f"https://github.com/bol-van/zapret/releases/download/{ZAPRET_VERSION}"
ZIP_NAME = f"zapret-{ZAPRET_VERSION}.zip"

ROOT = Path(__file__).resolve().parent.parent
ZAPRET_DIR = ROOT / "zapret"
BIN_DIR = ZAPRET_DIR / "bin"
FAKE_DIR = ZAPRET_DIR / "files" / "fake"
CACHE_DIR = ROOT / "_downloads"


def download_file(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=60) as resp, open(dest, "wb") as out:
        shutil.copyfileobj(resp, out)


def verify_sha256(zip_path: Path, sums_path: Path) -> None:
    digest = hashlib.sha256(zip_path.read_bytes()).hexdigest().lower()
    sums_text = sums_path.read_text(encoding="utf-8", errors="ignore").lower()
    for line in sums_text.splitlines():
        parts = line.strip().split()
        if len(parts) >= 2 and parts[0] == digest and ZIP_NAME.lower() in parts[-1]:
            print(f"[OK] SHA256 verified: {digest}")
            return
    raise RuntimeError(f"SHA256 mismatch for {ZIP_NAME}: {digest}")


def extract_zapret(zip_path: Path) -> None:
    BIN_DIR.mkdir(parents=True, exist_ok=True)
    FAKE_DIR.mkdir(parents=True, exist_ok=True)

    wanted_bins = {"winws.exe", "windivert.dll", "windivert64.sys", "cygwin1.dll"}
    extracted_bins: set[str] = set()
    fake_count = 0

    with zipfile.ZipFile(zip_path) as zf:
        entries = zf.namelist()
        # Prefer windows-x86_64 or win64 folder
        for entry in entries:
            low = entry.lower()
            if entry.endswith("/"):
                continue
            fname = os.path.basename(low)
            if fname in wanted_bins and ("x86_64" in low or "win64" in low or "windows" in low):
                # Avoid 32-bit x86 if 64-bit exists
                if "x86" in low and "x86_64" not in low:
                    continue
                target = BIN_DIR / os.path.basename(entry)
                with zf.open(entry) as src, open(target, "wb") as dst:
                    shutil.copyfileobj(src, dst)
                extracted_bins.add(fname)
                print(f"  -> {target}")
            elif "/files/fake/" in low and low.endswith(".bin"):
                target = FAKE_DIR / os.path.basename(entry)
                with zf.open(entry) as src, open(target, "wb") as dst:
                    shutil.copyfileobj(src, dst)
                fake_count += 1

    missing = wanted_bins - extracted_bins
    if missing:
        raise RuntimeError(f"Missing binaries after extraction: {sorted(missing)}")
    print(f"[OK] Extracted {len(extracted_bins)} binaries and {fake_count} fake payloads.")


def main() -> int:
    winws = BIN_DIR / "winws.exe"
    if winws.exists() and (BIN_DIR / "WinDivert64.sys").exists() and (FAKE_DIR / "tls_clienthello_www_google_com.bin").exists():
        print(f"[OK] Zapret already installed at {BIN_DIR}")
        return 0

    CACHE_DIR.mkdir(parents=True, exist_ok=True)
    sums_path = CACHE_DIR / "sha256sum.txt"
    zip_path = CACHE_DIR / ZIP_NAME

    try:
        print(f"Downloading {ZAPRET_VERSION} checksums and archive from bol-van/zapret...")
        download_file(f"{BASE_URL}/sha256sum.txt", sums_path)
        download_file(f"{BASE_URL}/{ZIP_NAME}", zip_path)
        verify_sha256(zip_path, sums_path)
        extract_zapret(zip_path)
        return 0
    except OSError as exc:
        print(f"\n[ERROR] OS blocked file access ({exc}).")
        print("Windows Defender often flags WinDivert/winws.exe as PUA/HackTool.")
        print(f"Please add an exclusion for: {ROOT}")
        print(f"PowerShell (Admin): Add-MpPreference -ExclusionPath '{ROOT}'")
        return 2
    except Exception as exc:
        print(f"\n[ERROR] Setup failed: {exc}")
        return 1
    finally:
        if zip_path.exists():
            try:
                zip_path.unlink()
            except OSError:
                pass


if __name__ == "__main__":
    sys.exit(main())
