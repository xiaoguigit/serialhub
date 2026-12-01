#!/usr/bin/env python3
"""
serialctl - command line client for SerialHub (stdlib only, Python 3.8+).

Connects to the SerialHub TCP port (default 2101) which broadcasts the serial
data of the debug board.  Every invocation opens one short connection, so data
that arrived before you connect is NOT replayed (use `monitor` to keep reading).

Examples
--------
  python3 serialctl.py status
  python3 serialctl.py read --seconds 3
  python3 serialctl.py write "AT+VERSION?" --crlf
  python3 serialctl.py expect "login:" --timeout 10
  python3 serialctl.py expect "root@" --send "id" --timeout 5
  python3 serialctl.py monitor

Exit codes: 0 ok, 2 timeout/not matched, 3 connection error, 4 usage.
"""
import argparse
import json
import os
import re
import socket
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

HOST = os.environ.get("SERIALHUB_HOST", "127.0.0.1")
PORT = int(os.environ.get("SERIALHUB_PORT", "2101"))
WEB = int(os.environ.get("SERIALHUB_WEB", "8080"))
TOKEN = os.environ.get("SERIALHUB_TOKEN", "")
VERSION = "1.1.10"   # stamped from VERSION by release.ps1

ANSI_RE = re.compile(
    rb"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)"      # OSC
    rb"|\x1b\[[0-9;?]*[ -/]*[@-~]"             # CSI
    rb"|\x1b[@-_]"                              # 2-char escape
)


def strip_ansi(data: bytes) -> bytes:
    return ANSI_RE.sub(b"", data)


def to_text(data: bytes, strip: bool = True) -> str:
    if strip:
        data = strip_ansi(data)
    return data.decode("utf-8", "replace")


def connect(host: str, port: int, timeout: float = 3.0) -> socket.socket:
    s = socket.create_connection((host, port), timeout=timeout)
    s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    return s


def http_json(path: str) -> dict:
    if TOKEN:
        path += ("&" if "?" in path else "?") + "token=" + urllib.parse.quote(TOKEN)
    # never go through a system proxy for the LAN address
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    url = "http://%s:%d%s" % (HOST, WEB, path)
    with opener.open(url, timeout=5) as r:
        return json.loads(r.read().decode("utf-8", "replace"))


def payload_bytes(text: str, hex_mode: bool, crlf: bool) -> bytes:
    if hex_mode:
        clean = re.sub(r"[^0-9a-fA-F]", "", text)
        if len(clean) % 2:
            clean = clean[:-1]
        data = bytes.fromhex(clean)
        if crlf:
            data += b"\r\n"
        return data
    data = text.encode("utf-8")
    if crlf:
        data += b"\r\n"
    return data


# ---------------------------------------------------------------- commands

def cmd_status(args) -> int:
    try:
        st = http_json("/api/status")
    except Exception as exc:                       # proxy down / wrong host
        print(json.dumps({"ok": False, "error": str(exc)}, ensure_ascii=False))
        return 3
    st["ok"] = True
    print(json.dumps(st, ensure_ascii=False, indent=2))
    return 0


def cmd_read(args) -> int:
    try:
        s = connect(HOST, PORT)
    except OSError as exc:
        print("connection error: %s" % exc, file=sys.stderr)
        return 3
    data = b""
    end = time.time() + args.seconds
    s.settimeout(0.2)
    try:
        while time.time() < end and len(data) < args.max_bytes:
            try:
                chunk = s.recv(4096)
            except socket.timeout:
                continue
            if not chunk:
                break
            data += chunk
    finally:
        s.close()
    text = to_text(data, not args.keep_ansi)
    if args.json:
        print(json.dumps({"ok": True, "bytes": len(data),
                          "data": data.decode("latin-1")}, ensure_ascii=False))
    else:
        sys.stdout.write(text)
        if text and not text.endswith("\n"):
            sys.stdout.write("\n")
    return 0


def cmd_write(args) -> int:
    data = payload_bytes(args.data, args.hex, args.crlf)
    try:
        s = connect(HOST, PORT)
    except OSError as exc:
        print("connection error: %s" % exc, file=sys.stderr)
        return 3
    try:
        s.sendall(data)
        if args.wait > 0:
            s.settimeout(0.2)
            end = time.time() + args.wait
            got = b""
            while time.time() < end:
                try:
                    chunk = s.recv(4096)
                except socket.timeout:
                    continue
                if not chunk:
                    break
                got += chunk
            if got:
                sys.stdout.write(to_text(got, not args.keep_ansi))
    finally:
        s.close()
    if args.json:
        print(json.dumps({"ok": True, "sent": len(data)}, ensure_ascii=False))
    return 0


def cmd_expect(args) -> int:
    try:
        s = connect(HOST, PORT)
    except OSError as exc:
        print("connection error: %s" % exc, file=sys.stderr)
        return 3
    data = b""
    matched = False
    try:
        if args.send:
            s.sendall(payload_bytes(args.send, False, True))
        s.settimeout(0.2)
        end = time.time() + args.timeout
        while time.time() < end:
            try:
                chunk = s.recv(4096)
            except socket.timeout:
                continue
            if not chunk:
                break
            data += chunk
            text = to_text(data, not args.keep_ansi)
            if (re.search(args.pattern, text) if args.regex else (args.pattern in text)):
                matched = True
                break
    finally:
        s.close()
    text = to_text(data, not args.keep_ansi)
    if args.json:
        print(json.dumps({"ok": matched, "matched": matched, "data": text},
                         ensure_ascii=False))
    else:
        sys.stdout.write(text)
        if text and not text.endswith("\n"):
            sys.stdout.write("\n")
    return 0 if matched else 2


def cmd_monitor(args) -> int:
    try:
        s = connect(HOST, PORT)
    except OSError as exc:
        print("connection error: %s" % exc, file=sys.stderr)
        return 3
    s.settimeout(1.0)
    sys.stderr.write("monitoring %s:%d (Ctrl+C to stop)\n" % (HOST, PORT))
    try:
        while True:
            try:
                chunk = s.recv(4096)
            except socket.timeout:
                continue
            if not chunk:
                break
            sys.stdout.write(to_text(chunk, not args.keep_ansi))
            sys.stdout.flush()
    except KeyboardInterrupt:
        pass
    finally:
        s.close()
    return 0


def cmd_ports(args) -> int:
    data = http_json("/api/ports")
    if args.json:
        print(json.dumps(data, ensure_ascii=False, indent=2))
        return 0
    ports = data.get("ports") or []
    print("version %s   updated %s" % (data.get("version", "?"), data.get("updated", "?")))
    print("%-8s %-8s %-18s %-10s %-10s %s" % ("section", "port", "serial", "tcp", "web", "state"))
    for p in ports:
        print("%-8s %-8s %-18s %-10s %-10s %s" % (
            p.get("section", ""), p.get("name", ""), p.get("serial", ""),
            p.get("tcp", ""), p.get("web", 0) or "off",
            "running" if p.get("running") else "stopped"))
    return 0


# ---------------------------------------------------------------- entry

def main() -> int:
    global HOST, PORT, WEB, TOKEN
    ap = argparse.ArgumentParser(description="SerialHub command line client")
    ap.add_argument("--host", default=HOST, help="SerialHub host (default %s)" % HOST)
    ap.add_argument("--port", type=int, default=PORT, help="TCP port (default %d)" % PORT)
    ap.add_argument("--web", type=int, default=WEB, help="HTTP port (default %d)" % WEB)
    ap.add_argument("--token", default=TOKEN, help="access token when the gateway requires one")
    ap.add_argument("--keep-ansi", action="store_true", help="do not strip ANSI escapes")
    ap.add_argument("--json", action="store_true", help="machine readable output")
    ap.add_argument("--version", action="version", version="serialctl " + VERSION)
    sub = ap.add_subparsers(dest="cmd", required=True)

    p = sub.add_parser("ports", help="list every configured port (from /api/ports)")
    p.set_defaults(func=cmd_ports)

    p = sub.add_parser("status", help="proxy status (baud, clients, upstream)")
    p.set_defaults(func=cmd_status)

    p = sub.add_parser("read", help="read data for N seconds")
    p.add_argument("--seconds", type=float, default=3.0)
    p.add_argument("--max-bytes", type=int, default=65536)
    p.set_defaults(func=cmd_read)

    p = sub.add_parser("write", help="write data to the serial port")
    p.add_argument("data")
    p.add_argument("--hex", action="store_true", help="data is hex, e.g. '03 41'")
    p.add_argument("--no-crlf", dest="crlf", action="store_false", help="do not append CRLF")
    p.set_defaults(crlf=True)
    p.add_argument("--wait", type=float, default=0.0, help="also capture the reply for N seconds")
    p.set_defaults(func=cmd_write)

    p = sub.add_parser("expect", help="wait until PATTERN appears (optionally send first)")
    p.add_argument("pattern")
    p.add_argument("--timeout", type=float, default=10.0)
    p.add_argument("--send", default=None, help="send this (with CRLF) before waiting")
    p.add_argument("--regex", action="store_true", help="PATTERN is a regular expression")
    p.set_defaults(func=cmd_expect)

    p = sub.add_parser("monitor", help="stream data until Ctrl+C")
    p.set_defaults(func=cmd_monitor)

    args = ap.parse_args()
    HOST, PORT, WEB = args.host, args.port, args.web
    TOKEN = args.token
    return args.func(args)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(130)
