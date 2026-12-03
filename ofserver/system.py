"""Host-system integration: cleanup of the old hosts method (removed in 0.3), game version detection."""
import ctypes
import glob
import os
import re
import shutil
import sys

from .protocol import ROOT

HOSTS = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), r"System32\drivers\etc\hosts")
MARK_BEGIN = "# >>> OverFieldOffline"
MARK_END = "# <<< OverFieldOffline"
SDK_REL = r"launcher_Data\Plugins\Win\PCSDK_release\PCSDKUI.exe"


def is_admin():
    try:
        return bool(ctypes.windll.shell32.IsUserAnAdmin())
    except Exception:
        return False


def relaunch_as_admin(args):
    params = " ".join(f'"{a}"' for a in [os.path.join(ROOT, "ofctl.py")] + list(args))
    r = ctypes.windll.shell32.ShellExecuteW(None, "runas", sys.executable, params + " --wait", ROOT, 1)
    return r > 32


# ---------------- hosts -----------------
def _read_hosts():
    with open(HOSTS, "rb") as f:
        raw = f.read()
    bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig", errors="replace")
    return text, bom


def _write_hosts(text, bom):
    data = text.encode("utf-8")
    if bom:
        data = b"\xef\xbb\xbf" + data
    with open(HOSTS, "wb") as f:
        f.write(data)


def _strip_block(text):
    return re.sub(re.escape(MARK_BEGIN) + r".*?" + re.escape(MARK_END) + r"\r?\n?", "", text, flags=re.S)


def hosts_installed():
    text, _ = _read_hosts()
    return MARK_BEGIN in text


def hosts_remove():
    text, bom = _read_hosts()
    new = _strip_block(text)
    if new != text:
        _write_hosts(new, bom)
        flush_dns()
        return True
    return False


def flush_dns():
    os.system("ipconfig /flushdns >nul 2>&1")


# ---------------- PCSDKUI swap -----------------
def sdk_path(game_dir):
    return os.path.join(game_dir, SDK_REL)


def sdk_state(game_dir):
    p = sdk_path(game_dir)
    if os.path.exists(p + ".orig"):
        return "fake"
    return "original" if os.path.exists(p) else "missing"


def sdk_restore(game_dir):
    p = sdk_path(game_dir)
    if os.path.exists(p + ".orig"):
        shutil.copy2(p + ".orig", p)
        os.remove(p + ".orig")
        cfgp = os.path.join(os.path.dirname(p), "fake_sdk.json")
        if os.path.exists(cfgp):
            os.remove(cfgp)
        return True
    return False


# ---------------- versions -----------------
def program_version(game_dir):
    try:
        with open(os.path.join(game_dir, "version"), encoding="utf-8") as f:
            return f.read().strip()
    except OSError:
        return "2026-10-24-12-00-58"


def patch_version(game_dir):
    pats = glob.glob(os.path.join(game_dir, r"launcher_Data\yoo\DefaultPackage\ManifestFiles\PackageManifest_DefaultPackage_*.bytes"))
    vers = sorted(re.search(r"_(\d{4}-\d\d-\d\d-\d\d-\d\d-\d\d)\.bytes$", p).group(1) for p in pats if re.search(r"_(\d{4}-\d\d-\d\d-\d\d-\d\d-\d\d)\.bytes$", p))
    return vers[-1] if vers else program_version(game_dir)


def find_resource(game_dir, name):
    """Locate a YooAsset file by basename in local caches (used to serve /Resources/... locally)."""
    global _res_index
    if _res_index is None:
        _res_index = {}
        roots = [os.path.join(game_dir, r"launcher_Data\StreamingAssets\yoo"), os.path.join(game_dir, r"launcher_Data\yoo")]
        for r in roots:  # later roots (download cache) override built-in
            for dirpath, _, files in os.walk(r):
                for fn in files:
                    _res_index[fn] = os.path.join(dirpath, fn)
    return _res_index.get(os.path.basename(name))


_res_index = None
