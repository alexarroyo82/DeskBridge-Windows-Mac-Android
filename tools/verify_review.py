"""Offline publication checks. Run from a clean checkout with Python 3.11+."""
from hashlib import sha256
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import unquote

root = Path(__file__).resolve().parents[1]
expected = {
    "windows": "a39a39eb44f408c7fe44f69139edf77ec71a8b23",
    "macos": "25206cb43b9e36d13b677c0187ebe9cfbbff2d76",
    "android": "f712090697e829a58cad8b2ab5c8adbcdbb2c7f4",
    "tests": "db2312821c2bd07948604c0e2e6d7fac9adeb200",
}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=root).decode().strip()


def require(condition, description):
    if not condition:
        raise SystemExit(description)


require(not git("status", "--porcelain", "--untracked-files=no"), "Tracked edits present")
for name, tree in expected.items():
    require(git("rev-parse", "HEAD:" + name) == tree, "Review version drift in " + name)
wrapper = root / "android/gradle/wrapper/gradle-wrapper.jar"
require(sha256(wrapper.read_bytes()).hexdigest() ==
        "b3a875ddc1f044746e1b1a55f645584505f4a10438c1afea9f15e92a7c42ec13",
        "Gradle wrapper differs")
links = 0
for name in git("ls-files").splitlines():
    page = root / name
    if page.suffix != ".md":
        continue
    for destination in re.findall(r"\]\(([^)]+)\)", page.read_text(encoding="utf8")):
        if destination.startswith(("https://", "#")):
            continue
        target = (page.parent / unquote(destination.split("#")[0])).resolve()
        require(target.is_relative_to(root) and target.exists(), f"{name} missing {destination}")
        links += 1
print(f"RC15 source trees and wrapper match. {links} local links verified.")
if "--windows" in sys.argv:
    exe = root / ".phase1/publish/DeskBridge.exe"
    require(sha256(exe.read_bytes()).hexdigest() ==
            "209ac08b741ae6aeda1f5b636d434aaae436c3ca8abf355d823eef53936c8fc5",
            "Expected the published RC15 executable")
    subprocess.run([sys.executable, "tests/windows_smoke.py"], cwd=root, check=True)
