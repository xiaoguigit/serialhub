#!/usr/bin/env python3
"""Fake debug board for testing SerialHub clients without hardware.

It joins the hub as one client; everything it writes is broadcast to the other
clients (which is what a real board looks like), and it replies to commands.
"""
import socket
import sys
import threading
import time

HOST = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
PORT = int(sys.argv[2]) if len(sys.argv) > 2 else 2101
ECHO = "--echo" in sys.argv          # behave like a tty: echo every byte back

s = socket.create_connection((HOST, PORT), timeout=5)
s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)


def emit(text: str) -> None:
    s.sendall(text.encode("utf-8", "replace"))


def ticker() -> None:
    n = 0
    while True:
        time.sleep(3)
        n += 1
        try:
            emit("\r\n[beat %d] temp=42.7C uptime=%ds\r\n# " % (n, n * 3))
        except OSError:
            return


emit("\r\nU-Boot 2024.01 (Nov 19 2026 - 12:00:00)\r\n"
     "DRAM:  2 GiB\r\n"
     "Hit any key to stop autoboot:  0\r\n"
     "login: ")

threading.Thread(target=ticker, daemon=True).start()

buf = b""
while True:
    try:
        chunk = s.recv(4096)
    except OSError:
        break
    if not chunk:
        break
    if ECHO:
        s.sendall(chunk)             # tty-style echo, before line handling
    buf += chunk
    while b"\n" in buf:
        line, buf = buf.split(b"\n", 1)
        cmd = line.replace(b"\r", b"").decode("utf-8", "replace").strip()
        if cmd == "":
            continue
        if cmd == "id":
            emit("\r\nuid=0(root) gid=0(root) groups=0(root)\r\n# ")
        elif cmd.upper().startswith("AT+VERSION"):
            emit("\r\nFW v2.3.1 build 2026-11-19\r\nOK\r\n# ")
        elif cmd == "reboot":
            emit("\r\nreboot: Restarting system\r\n")
        else:
            emit("\r\n%s: command not found\r\n# " % cmd)
