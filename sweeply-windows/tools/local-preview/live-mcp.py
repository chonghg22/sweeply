"""Run one MCP preview or one native confirmation for a temporary fixture file."""

import argparse
import ctypes
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile


def run():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture_exe", type=Path)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--dialog", choices=("none", "manual", "cancel"), default="none")
    parser.add_argument("--capture-exe", type=Path)
    args = parser.parse_args()
    if args.dialog == "cancel" and not args.capture_exe:
        parser.error("--dialog cancel requires the existing Sweeply.UiShots capture tool")

    root = Path(tempfile.mkdtemp(prefix="sweeply-preview-mcp-"))
    args.evidence.mkdir(parents=True, exist_ok=True)
    evidence = {"fixture": str(root), "mode": args.dialog}
    downloads = root / "Downloads"
    downloads.mkdir()
    marker = downloads / "sweeply-preview-manual.bin"
    expected = b"temporary preview fixture only\n" * 75000
    marker.write_bytes(expected)
    digest = hashlib.sha256(expected).hexdigest()

    process = subprocess.Popen(
        [str(args.fixture_exe.resolve(strict=True)), str(root)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8", text=True,
    )
    capture = None
    counter = 0

    def call(method, params):
        nonlocal counter
        counter += 1
        process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": counter, "method": method, "params": params}) + "\n")
        process.stdin.flush()
        response = json.loads(process.stdout.readline())
        if response.get("id") != counter or "result" not in response:
            raise RuntimeError(f"Unexpected MCP response: {response}")
        return response["result"]

    def tool(name, arguments):
        return call("tools/call", {"name": name, "arguments": arguments})["structuredContent"]

    try:
        call("initialize", {"protocolVersion": "2025-06-18", "clientInfo": {"name": "Sweeply local approval fixture"}})
        scan = tool("find_large_files", {"folder": "Downloads", "min_size_mb": 1})
        files = scan["files"]
        if len(files) != 1 or files[0]["name"] != marker.name:
            raise RuntimeError("Refusing a dialog unless the scan contains only the named temporary fixture.")
        arguments = {"scan_id": scan["scan_id"], "file_ids": [files[0]["id"]]}
        preview = tool("move_files_to_trash", arguments)
        if preview["status"] != "preview" or marker.read_bytes() != expected:
            raise RuntimeError("The preview did not leave the fixture intact.")
        evidence["preview"] = {key: value for key, value in preview.items() if key != "confirm_token"}
        evidence["sha256_before"] = digest
        print(f"Fixture: {marker} ({len(expected)} bytes). Operation: move this one file to the Recycle Bin.", flush=True)

        if args.dialog != "none":
            if args.dialog == "cancel":
                user32 = ctypes.windll.user32
                title = "Sweeply \u2014 \uc815\ub9ac \uc694\uccad \ud655\uc778"
                if user32.FindWindowW(None, title):
                    raise RuntimeError("A Sweeply confirmation window is already open.")
                image = args.evidence / "mcp-actual-cancel.png"
                capture = subprocess.Popen(
                    [str(args.capture_exe.resolve(strict=True)), "--screen", "external", "--wait", "12", "--out", str(image)],
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                )
            result = tool("move_files_to_trash", {**arguments, "confirm_token": preview["confirm_token"]})
            evidence["result"] = result
            if capture:
                output = capture.communicate(timeout=15)[0].decode("cp949", errors="replace")
                (args.evidence / "mcp-capture.log").write_text(output, encoding="utf-8")
                if capture.returncode != 0 or f"pid {process.pid})" not in output or not image.is_file():
                    raise RuntimeError("The capture did not observe this fixture's cancellation dialog.")
                if result.get("status") != "cancelled" or result.get("reason") != "user_cancelled":
                    raise RuntimeError(f"Expected user cancellation: {result}")
        evidence["fixture_retained"] = marker.exists()
        if marker.exists() and hashlib.sha256(marker.read_bytes()).hexdigest() != digest:
            raise RuntimeError("The fixture contents changed.")
        if args.dialog in ("none", "cancel") and not evidence["fixture_retained"]:
            raise RuntimeError("A preview or cancellation removed the temporary fixture.")
        if args.dialog == "manual" and evidence.get("result", {}).get("status") == "done":
            if evidence["fixture_retained"] or evidence["result"].get("permanently_deleted"):
                raise RuntimeError("The confirmed fixture was not moved to the Recycle Bin as expected.")
        print(f"Result: {evidence.get('result', {}).get('status', 'preview')}; fixture retained: {evidence['fixture_retained']}.")
    finally:
        (args.evidence / f"mcp-{args.dialog}.json").write_text(json.dumps(evidence, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        process.stdin.close()
        try:
            process.wait(timeout=8)
        except subprocess.TimeoutExpired:
            # This fixture process is owned by the runner.
            process.kill()
            process.wait()
        if capture and capture.poll() is None:
            capture.terminate()
            capture.wait()


if __name__ == "__main__":
    run()
