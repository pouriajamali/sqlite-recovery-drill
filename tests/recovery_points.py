"""Exercise the new command and its reports from a built source release."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys


def main():
    dotnet, app, output = sys.argv[1:]
    output = Path(output)
    command = [dotnet, app, "recovery-points", str(output)]
    result = subprocess.run(command, text=True, capture_output=True, timeout=45, check=True)
    assert "Selected recovery point: newer." in result.stdout
    assert "corrupt-newest (09:17 UTC): profile fail, integrity fail; loss not measured." in result.stdout
    receipt = output / "recovery-summary.json"
    original = receipt.read_bytes()
    report = json.loads(original)
    assert report["schema"] == "recovery-points-report-v1"
    assert report["complete"] is True
    assert report["selectedCandidate"] == "newer"
    assert report["freshness"] == report["externalCompleteness"] == "NOT_CHECKED"
    assert report["reference"]["jobIds"] == [101, 103, 108, 109, 115]
    assert report["reference"]["batchIds"] == [10, 20, 30]
    candidates = {candidate["id"]: candidate for candidate in report["candidates"]}
    assert list(candidates) == ["older", "newer", "corrupt-newest"]
    for name, missing_jobs, missing_batches in [
        ("older", [108, 109, 115], [20, 30]),
        ("newer", [115], [30]),
    ]:
        candidate = candidates[name]
        assert candidate["profileOutcome"] == candidate["integrityStatus"] == "pass"
        assert candidate["profileExitCode"] == 0 and candidate["eligible"] is True
        assert candidate["jobs"]["missingIds"] == missing_jobs
        assert candidate["batches"]["missingIds"] == missing_batches
        for kind, total in [("jobs", 5), ("batches", 3)]:
            gap = candidate[kind]
            assert gap["missingCount"] == len(gap["missingIds"])
            assert gap["presentCount"] == total - gap["missingCount"]
            assert gap["unexpectedIds"] == []
    damaged = candidates["corrupt-newest"]
    assert damaged["profileExitCode"] == 2 and damaged["profileComplete"] is True
    assert damaged["capturedAt"] > candidates["newer"]["capturedAt"]
    assert damaged["eligible"] is False and damaged["jobs"] is damaged["batches"] is None
    for name, candidate in candidates.items():
        health_dir = output / f"{name}-health"
        health_report = json.loads((health_dir / "summary.json").read_bytes())
        snapshot = output / f"{name}.sqlite"
        actual_hash = hashlib.sha256(snapshot.read_bytes()).hexdigest()
        assert actual_hash == candidate["inputSha256"] == health_report["inputSha256"]
        assert (health_dir / "report.html").is_file()
        assert not (health_dir / "trial.sqlite").exists()
        if name == "corrupt-newest":
            assert health_report["checks"][0]["code"] == "INTEGRITY_FAILED"
    retry = subprocess.run(command, text=True, capture_output=True, timeout=15)
    assert retry.returncode == 1 and receipt.read_bytes() == original
    print(result.stdout, end="")
    print("PASS independent loss oracle, corrupt control, report hashes, cleanup and output collision")


if __name__ == "__main__":
    main()
