"""Register Chrome/Edge/Yandex Native Messaging Host in HKCU (no Admin needed)."""

from __future__ import annotations

import json
import sys
import winreg
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXT_DIR = ROOT / "chrome_extension"
NATIVE_DIR = EXT_DIR / "native_host"
MANIFEST_PATH = NATIVE_DIR / "com.youtubefix.goodline.json"
HOST_EXE = NATIVE_DIR / "native_host.exe"

EXT_ID = "hkkhmjggilplpjbffojbgohhchgapofj"
HOST_NAME = "com.youtubefix.goodline"

REG_PATHS = [
    rf"Software\Google\Chrome\NativeMessagingHosts\{HOST_NAME}",
    rf"Software\Microsoft\Edge\NativeMessagingHosts\{HOST_NAME}",
    rf"Software\Chromium\NativeMessagingHosts\{HOST_NAME}",
    rf"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\{HOST_NAME}",
    rf"Software\Vivaldi\NativeMessagingHosts\{HOST_NAME}",
    rf"Software\Yandex\YandexBrowser\NativeMessagingHosts\{HOST_NAME}",
]


def main() -> int:
    if not HOST_EXE.exists():
        print(f"[ERROR] Missing {HOST_EXE}")
        return 1

    manifest = {
        "name": HOST_NAME,
        "description": "YouTube Fix Goodline Isolated DPI Bypass Host",
        "path": str(HOST_EXE),
        "type": "stdio",
        "allowed_origins": [f"chrome-extension://{EXT_ID}/"],
    }
    MANIFEST_PATH.write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf-8")

    for reg_path in REG_PATHS:
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, reg_path) as key:
            winreg.SetValueEx(key, "", 0, winreg.REG_SZ, str(MANIFEST_PATH))
        print(f"[OK] Registered HKCU\\{reg_path}")

    print(f"[OK] Extension folder: {EXT_DIR}")
    print(f"[OK] Host executable:  {HOST_EXE}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
