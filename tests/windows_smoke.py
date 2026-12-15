"""Run only the reviewed self-test and synthetic Flight Recorder test."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile


def main():
    root = Path(__file__).resolve().parents[1]
    scratch = root / ".phase1"
    executable = scratch / "publish" / "DeskBridge.exe"
    if not executable.is_file():
        raise SystemExit("Build the portfolio executable into .phase1/publish first.")

    with executable.open("rb") as binary:
        digest = hashlib.file_digest(binary, "sha256").hexdigest()
    sandbox = Path(tempfile.mkdtemp(prefix="deskbridge-smoke-", dir=scratch))
    env = dict(os.environ)
    env.update(
        DESKBRIDGE_FIXTURE_ONLY="1",
        TEMP=str(sandbox),
        TMP=str(sandbox),
        DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(sandbox / "bundle"),
    )
    results = []
    for mode in ("self-test", "flight-test"):
        receipt = sandbox / f"{mode}.json"
        with (sandbox / f"{mode}.log").open("wb") as log:
            run = subprocess.run(
                [executable, f"--{mode}", receipt],
                env=env,
                cwd=sandbox,
                stdin=subprocess.DEVNULL,
                stdout=log,
                stderr=subprocess.STDOUT,
                timeout=90,
            )
        result = {"mode": mode, "exit": run.returncode}
        if receipt.is_file():
            data = json.loads(receipt.read_bytes())
            result.update(passed=data["Passed"], failed=data["Failed"])
        results.append(result)
    report = {"exeSHA256": digest, "suites": results}
    # Keep both receipts and their disposable fixture data out of Git.
    (sandbox / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report))
    print(f"Receipts saved in {sandbox.relative_to(root)}")
    return int(any(row["exit"] or row.get("failed", 1) for row in results))


if __name__ == "__main__":
    raise SystemExit(main())
