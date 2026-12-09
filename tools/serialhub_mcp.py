#!/usr/bin/env python3
"""
serialhub_mcp - Model Context Protocol (stdio) server for SerialHub.

Exposes the debug board's serial port to AI agents (Claude Code, Codex, ...)
as four tools:

  serial_status  - proxy / serial state
  serial_read    - read what the board prints (N seconds)
  serial_write   - send text (or hex bytes) to the board
  serial_expect  - send + wait for a pattern (login prompt, "OK", ...)

Standard library only (Python 3.8+), speaks newline-delimited JSON-RPC 2.0
on stdin/stdout.

Run:
    python3 serialhub_mcp.py --host 172.16.12.107 --port 2101 --web 8080
"""
import json
import os
import re
import socket
import sys
import time
import urllib.parse
import urllib.request

HOST = os.environ.get("SERIALHUB_HOST", "127.0.0.1")
TOKEN = os.environ.get("SERIALHUB_TOKEN", "")

# name -> (tcp_port, web_port); a single-port setup ends up as {"default": (...)}
PORTS = {}
DEFAULT_PORT = None


def add_port(name: str, tcp: int, web: int) -> None:
    global DEFAULT_PORT
    PORTS[name] = (tcp, web)
    if DEFAULT_PORT is None:
        DEFAULT_PORT = name


def resolve(args: dict):
    """Pick the port the tool call refers to; raise a helpful error otherwise."""
    name = args.get("port") or DEFAULT_PORT
    if name not in PORTS:
        raise ValueError("未知端口 %r，可用：%s" % (name, ", ".join(sorted(PORTS))))
    return PORTS[name]

ANSI_RE = re.compile(
    rb"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)"
    rb"|\x1b\[[0-9;?]*[ -/]*[@-~]"
    rb"|\x1b[@-_]"
)

VERSION = "1.1.16"   # stamped from VERSION by release.ps1

PROTOCOL_VERSION = "2024-11-05"


def strip_ansi(data: bytes) -> bytes:
    return ANSI_RE.sub(b"", data)


def to_text(data: bytes, strip: bool = True) -> str:
    return (strip_ansi(data) if strip else data).decode("utf-8", "replace")


def connect(tcp_port: int, timeout: float = 3.0) -> socket.socket:
    s = socket.create_connection((HOST, tcp_port), timeout=timeout)
    s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    return s


def http_json(path: str, web_port: int) -> dict:
    # never go through a system proxy for the LAN address
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    if TOKEN:
        path += ("&" if "?" in path else "?") + "token=" + urllib.parse.quote(TOKEN)
    url = "http://%s:%d%s" % (HOST, web_port, path)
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


# ---------------------------------------------------------------- tools

def tool_status(args: dict) -> str:
    if args.get("port") in (None, "", "all") and len(PORTS) > 1:
        out = {}
        for name in sorted(PORTS):
            tcp, web = PORTS[name]
            try:
                st = http_json("/api/status", web)
                st["reachable"] = True
            except Exception as exc:
                st = {"reachable": False, "error": str(exc), "tcp": tcp, "web": web}
            out[name] = st
        return json.dumps(out, ensure_ascii=False, indent=2)
    tcp, web = resolve(args)
    st = http_json("/api/status", web)
    st["reachable"] = True
    st["port_name"] = args.get("port") or DEFAULT_PORT
    st["tcp"] = tcp
    st["web"] = web
    return json.dumps(st, ensure_ascii=False, indent=2)


def tool_ports(args: dict) -> str:
    """Ask any gateway for the catalogue the panel publishes."""
    last = None
    for name in sorted(PORTS):
        tcp, web = PORTS[name]
        try:
            data = http_json("/api/ports", web)
            data["queried_port"] = name
            return json.dumps(data, ensure_ascii=False, indent=2)
        except Exception as exc:                 # try the next configured port
            last = exc
    raise RuntimeError("所有端口的 /api/ports 都取不到：%s" % last)


def tool_read(args: dict) -> str:
    seconds = float(args.get("seconds", 2))
    max_bytes = int(args.get("max_bytes", 65536))
    strip = bool(args.get("strip_ansi", True))
    tcp, _web = resolve(args)
    s = connect(tcp)
    data = b""
    end = time.time() + seconds
    s.settimeout(0.2)
    try:
        while time.time() < end and len(data) < max_bytes:
            try:
                chunk = s.recv(4096)
            except socket.timeout:
                continue
            if not chunk:
                break
            data += chunk
    finally:
        s.close()
    text = to_text(data, strip)
    if not text:
        return "(no data in %.1fs)" % seconds
    return text


def tool_write(args: dict) -> str:
    data = payload_bytes(str(args.get("data", "")),
                         str(args.get("encoding", "ascii")) == "hex",
                         bool(args.get("append_crlf", True)))
    wait = float(args.get("wait", 0.0))
    tcp, _web = resolve(args)
    s = connect(tcp)
    got = b""
    try:
        s.sendall(data)
        if wait > 0:
            s.settimeout(0.2)
            end = time.time() + wait
            while time.time() < end:
                try:
                    chunk = s.recv(4096)
                except socket.timeout:
                    continue
                if not chunk:
                    break
                got += chunk
    finally:
        s.close()
    out = "sent %d byte(s)" % len(data)
    if got:
        out += "\n--- response ---\n" + to_text(got, True)
    return out


def tool_expect(args: dict) -> str:
    pattern = str(args.get("pattern", ""))
    timeout = float(args.get("timeout", 10))
    use_regex = bool(args.get("regex", False))
    strip = bool(args.get("strip_ansi", True))
    send = args.get("send")
    tcp, _web = resolve(args)
    s = connect(tcp)
    data = b""
    matched = False
    try:
        if send:
            s.sendall(payload_bytes(str(send), False, True))
        s.settimeout(0.2)
        end = time.time() + timeout
        while time.time() < end:
            try:
                chunk = s.recv(4096)
            except socket.timeout:
                continue
            if not chunk:
                break
            data += chunk
            text = to_text(data, strip)
            hit = re.search(pattern, text) if use_regex else (pattern in text)
            if hit:
                matched = True
                break
    finally:
        s.close()
    body = to_text(data, strip)
    head = "MATCHED" if matched else "TIMEOUT"
    return "%s after waiting for %r\n--- output ---\n%s" % (head, pattern, body or "(nothing)")


TOOLS = [
    {
        "name": "serial_ports",
        "description": (
            "列出调试机上所有已配置的串口（来自面板发布的 /api/ports）：名称、串口、波特率、"
            "TCP/Web 端口、是否在运行。多串口时先用它确认 port 参数该填什么。"
        ),
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
        "handler": tool_ports,
    },
    {
        "name": "serial_status",
        "description": (
            "查询串口代理状态：串口是否打开、波特率、已连接客户端数、上游是否连通。"
            "调用其它串口工具前可先用它确认代理在运行。返回 JSON。"
        ),
        "inputSchema": {"type": "object", "properties": {"port": {"type": "string", "description": "端口名（多串口时指定）；省略则用第一个/全部"}}, "additionalProperties": False},
        "handler": tool_status,
    },
    {
        "name": "serial_read",
        "description": (
            "读取调试板卡串口在接下来 N 秒内输出的数据（不含连接前的历史数据，"
            "历史请从 Web 监控页看）。适合看启动日志、内核打印、周期状态输出。"
            "ANSI 转义序列默认被去掉。"
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "port": {"type": "string", "description": "端口名（多串口时指定），省略用默认端口"},
                "seconds": {"type": "number", "description": "读取时长，默认 2 秒"},
                "max_bytes": {"type": "integer", "description": "最多读取字节数，默认 65536"},
                "strip_ansi": {"type": "boolean", "description": "是否去掉 ANSI 控制序列，默认 true"},
            },
            "additionalProperties": False,
        },
        "handler": tool_read,
    },
    {
        "name": "serial_write",
        "description": (
            "向调试板卡串口写入数据。默认按 UTF-8 发送并自动追加 CRLF（像在终端敲回车）。"
            "需要发送原始字节时把 encoding 设为 hex，例如 data='03' 表示 Ctrl+C。"
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "port": {"type": "string", "description": "端口名（多串口时指定），省略用默认端口"},
                "data": {"type": "string", "description": "要发送的内容（文本或十六进制）"},
                "encoding": {"type": "string", "enum": ["ascii", "hex"], "description": "默认 ascii"},
                "append_crlf": {"type": "boolean", "description": "是否追加 CRLF，默认 true"},
                "wait": {"type": "number", "description": "发送后顺便等待并回显多少秒，默认 0"},
            },
            "required": ["data"],
            "additionalProperties": False,
        },
        "handler": tool_write,
    },
    {
        "name": "serial_expect",
        "description": (
            "发送指令并等待期望文本出现（最常用的交互方式）：例如 send='root' 后等 'Password:'，"
            "或等 'login:'、'OK'、'#'。超时会返回已收到的全部输出，便于判断卡在哪一步。"
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "port": {"type": "string", "description": "端口名（多串口时指定），省略用默认端口"},
                "pattern": {"type": "string", "description": "期望出现的文本（或正则）"},
                "timeout": {"type": "number", "description": "最长等待秒数，默认 10"},
                "send": {"type": "string", "description": "等待前先发送的指令（自动加 CRLF）"},
                "regex": {"type": "boolean", "description": "pattern 按正则解释，默认 false"},
                "strip_ansi": {"type": "boolean", "description": "是否去掉 ANSI 控制序列，默认 true"},
            },
            "required": ["pattern"],
            "additionalProperties": False,
        },
        "handler": tool_expect,
    },
]


# ---------------------------------------------------------------- protocol

def send(msg: dict) -> None:
    sys.stdout.write(json.dumps(msg, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def error(msg_id, code: int, message: str) -> dict:
    return {"jsonrpc": "2.0", "id": msg_id,
            "error": {"code": code, "message": message}}


def handle(msg: dict) -> None:
    method = msg.get("method")
    msg_id = msg.get("id")

    if method == "initialize":
        send({"jsonrpc": "2.0", "id": msg_id, "result": {
            "protocolVersion": PROTOCOL_VERSION,
            "capabilities": {"tools": {"listChanged": False}},
            "serverInfo": {"name": "serialhub", "version": VERSION},
        }})
        return

    if method in ("notifications/initialized", "notifications/cancelled"):
        return

    if method == "ping":
        send({"jsonrpc": "2.0", "id": msg_id, "result": {}})
        return

    if method == "tools/list":
        send({"jsonrpc": "2.0", "id": msg_id, "result": {
            "tools": [{"name": t["name"], "description": t["description"],
                       "inputSchema": t["inputSchema"]} for t in TOOLS],
        }})
        return

    if method == "tools/call":
        params = msg.get("params") or {}
        name = params.get("name")
        args = params.get("arguments") or {}
        tool = next((t for t in TOOLS if t["name"] == name), None)
        if not tool:
            send(error(msg_id, -32602, "unknown tool: %s" % name))
            return
        try:
            text = tool["handler"](args)
            send({"jsonrpc": "2.0", "id": msg_id, "result": {
                "content": [{"type": "text", "text": text}], "isError": False}})
        except Exception as exc:
            send({"jsonrpc": "2.0", "id": msg_id, "result": {
                "content": [{"type": "text",
                             "text": "SerialHub error: %s" % exc}], "isError": True}})
        return

    if msg_id is not None:
        send(error(msg_id, -32601, "method not found: %s" % method))


def parse_ports(spec: str) -> None:
    """com1=2101:8080,com2=2102:8081  (name and web port are optional)"""
    for item in spec.split(","):
        item = item.strip()
        if not item:
            continue
        name, _, rest = item.partition("=")
        if not rest:
            rest, name = name, "default"
        tcp, _, web = rest.partition(":")
        add_port(name.strip() or "default", int(tcp), int(web or 8080))


def main() -> int:
    global HOST, TOKEN, DEFAULT_PORT
    # JSON-RPC on stdio must be UTF-8 regardless of the Windows console codepage
    for stream in (sys.stdin, sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", newline="\n")
        except Exception:
            pass
    argv = sys.argv[1:]
    i = 0
    explicit_name = False
    while i < len(argv):
        if argv[i] == "--host" and i + 1 < len(argv):
            HOST = argv[i + 1]; i += 2
        elif argv[i] == "--token" and i + 1 < len(argv):
            TOKEN = argv[i + 1]; i += 2
        elif argv[i] == "--ports" and i + 1 < len(argv):
            parse_ports(argv[i + 1]); explicit_name = True; i += 2
        elif argv[i] == "--port" and i + 1 < len(argv):
            tcp = int(argv[i + 1])
            web = 8080
            if i + 3 < len(argv) and argv[i + 2] == "--web":
                web = int(argv[i + 3]); i += 2
            add_port("default", tcp, web); i += 2
        elif argv[i] == "--web" and i + 1 < len(argv):
            i += 2
        elif argv[i] in ("--version", "-v"):
            sys.stdout.write("serialhub-mcp " + VERSION + "\n"); return 0
        else:
            i += 1
    if not PORTS:
        add_port("default", int(os.environ.get("SERIALHUB_PORT", "2101")),
                 int(os.environ.get("SERIALHUB_WEB", "8080")))

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError:
            continue
        try:
            handle(msg)
        except Exception as exc:                 # never die on one bad request
            sys.stderr.write("serialhub-mcp: %s\n" % exc)
            sys.stderr.flush()
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(0)
