#!/usr/bin/env python3
"""
install_mcp.py - register SerialHub as an MCP server for AI agents.

Runs on the machine where the agent lives (Linux / macOS / Windows).
It tries, in this order:

  1. Claude Code CLI  -> `claude mcp add serialhub -- <python> serialhub_mcp.py ...`
  2. Codex CLI        -> append [mcp_servers.serialhub] to ~/.codex/config.toml
  3. prints the exact snippets to paste if neither CLI is present

Examples
--------
  python3 install_mcp.py --host 172.16.12.107
  python3 install_mcp.py --host 172.16.12.107 --port 2101 --web 8080 --dry-run
  python3 install_mcp.py --uninstall
"""
import argparse
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
MCP = os.path.join(HERE, "serialhub_mcp.py")
SKILL = os.path.join(HERE, "skills", "serial")
NAME = "serialhub"


def run(cmd, dry):
    print("  $ " + " ".join(cmd))
    if dry:
        return 0
    try:
        p = subprocess.run(cmd, check=False)
        return p.returncode
    except OSError as exc:
        print("    ! %s" % exc)
        return 1


def mcp_args(args):
    out = ["--host", args.host]
    if args.ports:
        out += ["--ports", args.ports]
    else:
        out += ["--port", str(args.port), "--web", str(args.web)]
    if args.token:
        out += ["--token", args.token]
    return out


def claude_install(args, dry):
    if args.uninstall:
        run(["claude", "mcp", "remove", NAME], dry)
        return
    run(["claude", "mcp", "add", NAME, "--", args.python, MCP] + mcp_args(args), dry)


def codex_config_path():
    return os.path.join(os.path.expanduser("~"), ".codex", "config.toml")


def codex_install(args, dry):
    path = codex_config_path()
    toml_args = ", ".join('"%s"' % a.replace("\\", "\\\\") for a in mcp_args(args))
    block = (
        "\n[mcp_servers.%s]\n"
        'command = "%s"\n'
        "args = [%s]\n"
    ) % (NAME, args.python.replace("\\", "\\\\"), toml_args)

    if args.uninstall:
        if not os.path.exists(path):
            print("  (no %s)" % path)
            return
        text = open(path, encoding="utf-8").read()
        if "[mcp_servers.%s]" % NAME not in text:
            print("  (not registered in %s)" % path)
            return
        out, skipping = [], False
        for line in text.splitlines():
            if line.strip() == "[mcp_servers.%s]" % NAME:
                skipping = True
                continue
            if skipping and line.startswith("[") and line.strip() != "[mcp_servers.%s]" % NAME:
                skipping = False
            if not skipping:
                out.append(line)
        if not dry:
            open(path, "w", encoding="utf-8").write("\n".join(out).rstrip() + "\n")
        print("  removed from %s" % path)
        return

    if os.path.exists(path):
        text = open(path, encoding="utf-8").read()
        if "[mcp_servers.%s]" % NAME in text:
            print("  already registered in %s" % path)
            return
    print("  append to %s:" % path)
    print(block)
    if not dry:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "a", encoding="utf-8") as f:
            f.write(block)
        print("  written")


def install_skill(args, dry):
    home = os.path.expanduser("~")
    dst = os.path.join(home, ".claude", "skills", "serial")
    if args.uninstall:
        if os.path.isdir(dst):
            print("  remove %s" % dst)
            if not dry:
                shutil.rmtree(dst)
        return
    if not os.path.isdir(SKILL):
        print("  (skill folder missing: %s)" % SKILL)
        return
    print("  copy %s -> %s" % (SKILL, dst))
    if not dry:
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        if os.path.isdir(dst):
            shutil.rmtree(dst)
        shutil.copytree(SKILL, dst)


def check(args) -> int:
    import socket
    import urllib.request
    print("checking %s:%d (tcp) ..." % (args.host, args.port))
    try:
        s = socket.create_connection((args.host, args.port), timeout=5)
        s.close()
    except OSError as exc:
        print("  TCP FAILED: %s" % exc)
        return 2
    print("  TCP ok")

    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    url = "http://%s:%d/api/status" % (args.host, args.web)
    try:
        with opener.open(url, timeout=5) as r:
            import json
            st = json.loads(r.read().decode("utf-8", "replace"))
    except Exception as exc:
        print("  HTTP /api/status FAILED: %s" % exc)
        print("  (the serial side still works; only the web gateway is unreachable)")
        return 0
    print("  serial   : %s" % st.get("serial"))
    print("  upstream : %s" % st.get("upstream"))
    print("  clients  : %s" % st.get("viewers"))
    if not st.get("upstream"):
        print("  WARNING: the proxy is running but not connected to the serial port")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="register SerialHub MCP for Claude Code / Codex")
    ap.add_argument("--host", default="127.0.0.1", help="SerialHub host the agent should use")
    ap.add_argument("--port", type=int, default=2101)
    ap.add_argument("--web", type=int, default=8080)
    ap.add_argument("--python", default=sys.executable, help="python interpreter to record")
    ap.add_argument("--token", default="", help="access token (when the gateway requires one)")
    ap.add_argument("--ports", default="", help='multi-port spec, e.g. "com1=2101:8080,com2=2102:8081"')
    ap.add_argument("--uninstall", action="store_true")
    ap.add_argument("--dry-run", action="store_true", help="only print what would be done")
    ap.add_argument("--check", action="store_true", help="only test connectivity to the proxy")
    args = ap.parse_args()

    if args.check:
        return check(args)

    print("SerialHub MCP installer")
    print("  script : " + MCP)
    print("  target : %s  %s" % (args.host, args.ports or ("tcp %d / web %d" % (args.port, args.web))))
    if args.token:
        print("  token  : (set)")
    print("  python : " + args.python)

    have_claude = shutil.which("claude") is not None
    have_codex = shutil.which("codex") is not None

    print("\n[1/3] Claude Code")
    if have_claude:
        claude_install(args, args.dry_run)
    else:
        print("  claude CLI not found; run this yourself:")
        q = lambda s: '"%s"' % s if " " in s else s
        cmd = " ".join(q(x) for x in ["claude", "mcp", "add", NAME, "--", args.python, MCP] + mcp_args(args))
        print("  " + cmd)

    print("\n[2/3] Codex")
    if have_codex or os.path.exists(codex_config_path()):
        codex_install(args, args.dry_run)
    else:
        print("  (no ~/.codex/config.toml, nothing written; snippet follows)")
        codex_install(args, args.dry_run)

    print("\n[3/3] Claude skill (optional)")
    install_skill(args, args.dry_run)

    print("\ndone." + ("  [dry-run: nothing changed]" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
