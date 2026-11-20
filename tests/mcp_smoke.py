#!/usr/bin/env python3
"""Smoke test for serialhub_mcp.py: drives the MCP handshake over stdio."""
import json
import subprocess
import sys
from pathlib import Path

MCP = str(Path(__file__).resolve().parents[1] / "tools" / "serialhub_mcp.py")


def main() -> int:
    import os
    extra = os.environ.get("MCP_ARGS", "--ports com1=2101:8080").split()
    proc = subprocess.Popen(
        [sys.executable, MCP, "--host", "127.0.0.1"] + extra,
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        text=True, encoding="utf-8", bufsize=1)

    def rpc(obj):
        proc.stdin.write(json.dumps(obj, ensure_ascii=False) + "\n")
        proc.stdin.flush()
        line = proc.stdout.readline()
        if not line:
            raise RuntimeError("server closed: " + proc.stderr.read())
        return json.loads(line)

    ok = True

    r = rpc({"jsonrpc": "2.0", "id": 1, "method": "initialize",
             "params": {"protocolVersion": "2024-11-05", "capabilities": {},
                        "clientInfo": {"name": "smoke", "version": "0"}}})
    info = r["result"]["serverInfo"]
    print("initialize ->", info["name"], info["version"],
          "protocol", r["result"]["protocolVersion"])
    ok &= info["name"] == "serialhub"

    proc.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
    proc.stdin.flush()

    r = rpc({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
    names = [t["name"] for t in r["result"]["tools"]]
    print("tools      ->", names)
    ok &= set(names) == {"serial_ports", "serial_status", "serial_read", "serial_write", "serial_expect"}

    r = rpc({"jsonrpc": "2.0", "id": 21, "method": "tools/call",
             "params": {"name": "serial_ports", "arguments": {}}})
    text = r["result"]["content"][0]["text"]
    print("ports      ->", " ".join(text.split())[:90])
    ok &= '"ports"' in text

    r = rpc({"jsonrpc": "2.0", "id": 3, "method": "tools/call",
             "params": {"name": "serial_status", "arguments": {}}})
    text = r["result"]["content"][0]["text"]
    print("status     ->", text.replace("\n", " ")[:90])
    ok &= '"upstream": true' in text

    r = rpc({"jsonrpc": "2.0", "id": 4, "method": "tools/call",
             "params": {"name": "serial_expect",
                        "arguments": {"pattern": "#", "send": "id", "timeout": 5}}})
    text = r["result"]["content"][0]["text"]
    print("expect     ->", text.splitlines()[0])
    ok &= text.startswith("MATCHED")

    r = rpc({"jsonrpc": "2.0", "id": 5, "method": "tools/call",
             "params": {"name": "serial_write",
                        "arguments": {"data": "AT+VERSION?", "wait": 1}}})
    text = r["result"]["content"][0]["text"]
    print("write      ->", text.splitlines()[0], "| has reply:", "FW v2.3.1" in text)
    ok &= "FW v2.3.1" in text

    r = rpc({"jsonrpc": "2.0", "id": 6, "method": "tools/call",
             "params": {"name": "no_such_tool", "arguments": {}}})
    print("bad tool   ->", r.get("error", {}).get("message"))
    ok &= "error" in r

    proc.terminate()
    print("\nRESULT:", "PASS" if ok else "FAIL")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
