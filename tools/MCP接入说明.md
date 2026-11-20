# SerialHub MCP 接入说明

> 这份文件随安装包一起发布（`tools\MCP接入说明.md`）。
> 目标：让 **Claude Code / Codex / 其他支持 MCP 的 Agent** 能直接读写调试板卡的串口。

---

## 1. 它是什么

调试电脑上跑着 SerialHub，独占打开板卡串口（如 `COM7`），并把数据广播到 TCP `2101`，
同时提供 HTTP/SSE `8080`。

Agent 所在的机器（通常是 Linux 开发机）只要网络能到这两个端口，就能通过本目录里的
`serialhub_mcp.py` 把串口能力变成 MCP 工具。

```
Claude Code / Codex ──MCP(stdio)──► serialhub_mcp.py ──TCP 2101 / HTTP 8080──► 调试电脑 ──► 板卡
```

**不需要**在调试电脑上装任何 Agent；也**不需要** Tabby 之类的图形终端。

---

## 2. 前置条件

| 项目 | 要求 |
|---|---|
| 调试电脑 | SerialHub 已启动（面板显示"运行中"，或 `serialctl.py status` 能通） |
| Agent 机器 | Python **3.8+**（只用标准库，无需 pip 安装任何包） |
| 网络 | Agent 机器能访问调试电脑的 `2101`（TCP）和 `8080`（HTTP） |
| 权限 | 注册 MCP 只需当前用户权限 |

> 调试电脑的 IP 在面板上能看到，面板中间还会直接显示当前端口的网页地址（点「复制地址」即可）。
> 下文用 `172.16.12.107` 举例。

> **版本**：本目录的脚本与安装包同版本（`release.ps1` 会把 `VERSION` 写进 `serialhub_mcp.py` 的
> `VERSION` 常量）。用 `serialhub_mcp.py --version` 或 `serial_status` 里的 `version` 核对。

---

## 3. 三步接入

### 第 1 步：把 `tools` 目录拷到 Agent 机器

从安装目录（`C:\Program Files\SerialHub\tools`）或绿色包里的 `tools\` 拷过去：

```bash
scp -r tools/ me@172.16.11.222:/opt/serialhub/
# 或者直接把整个 tools 目录解压/复制到任意位置
```

目录内容：

```
tools/
├─ install_mcp.py          ← 安装器（本文档的主角）
├─ serialhub_mcp.py        ← MCP 服务器本体
├─ serialctl.py            ← 命令行客户端（无 MCP 时用）
├─ MCP接入说明.md          ← 本文档
└─ skills/serial/SKILL.md  ← Claude Code 技能（可选）
```

### 第 2 步：连通性自检

```bash
python3 /opt/serialhub/tools/install_mcp.py --check --host 172.16.12.107
```

正常输出：

```
checking 172.16.12.107:2101 (tcp) ...
  TCP ok
  serial   : COM7 115200 8n1
  upstream : True
  clients  : 2
```

- 退出码 `0` = 正常；`2` = 连不上（检查 IP、代理是否启动、防火墙）。

### 第 3 步：注册 MCP

```bash
python3 /opt/serialhub/tools/install_mcp.py --host 172.16.12.107
```

安装器会自动做三件事（做不到就打印可复制的片段）：

1. 检测到 `claude` 命令 → 执行
   `claude mcp add serialhub -- python3 .../serialhub_mcp.py --host 172.16.12.107 --port 2101 --web 8080`
2. 往 `~/.codex/config.toml` 写入
   ```toml
   [mcp_servers.serialhub]
   command = "python3"
   args = ["/opt/serialhub/tools/serialhub_mcp.py",
           "--host", "172.16.12.107", "--port", "2101", "--web", "8080"]
   ```
3. 把 `skills/serial` 复制到 `~/.claude/skills/serial`（让 Claude 知道何时该用串口）

常用参数：

| 参数 | 说明 |
|---|---|
| `--host` / `--port` / `--web` | 调试电脑地址与端口 |
| `--python` | 要记录到配置里的解释器（默认当前 `sys.executable`，路径带空格会自动加引号） |
| `--dry-run` | 只打印要做什么，不落盘 |
| `--check` | 只做连通性自检 |
| `--uninstall` | 反向卸载（删 MCP 注册与技能） |

---

## 3.5 多个串口时怎么接（推荐：一个 MCP 管所有口）

调试机上一个端口一套管线（见主 README「多串口」一节）：`COM7 → 2101/8080`、`COM12 → 2102/8081`。
MCP 的**一个 server 实例只绑定一个 TCP 端口**，所以：

**方式一（推荐）**：一个 MCP 实例管全部端口，工具里用 `port` 参数选口。

```bash
python3 install_mcp.py --host 172.16.12.107 --ports "com1=2101:8080,com2=2102:8081"
```

生成的注册等价于：

```bash
claude mcp add serialhub -- python3 /opt/serialhub/tools/serialhub_mcp.py \
    --host 172.16.12.107 --ports "com1=2101:8080,com2=2102:8081"
```

之后 Agent 调用时带上 `port`：

```json
{"name":"serial_expect","arguments":{"port":"com2","pattern":"#","send":"uname -a"}}
```

`serial_status(port="all")` 会一次返回所有端口的状态。

**方式二**：每个端口一个 MCP 实例（名字不同即可）：

```bash
claude mcp add serialhub_b -- python3 /opt/serialhub/tools/serialhub_mcp.py \
    --host 172.16.12.107 --port 2102 --web 8081
```

**网关开了令牌时**：所有方式都加 `--token 你的令牌`；`install_mcp.py` 直接传 `--token` 即可。

两个 MCP 各自暴露 `serial_status/serial_read/serial_write/serial_expect`，
Agent 会按名字（`serialhub` / `serialhub_b`）区分。

`--check` 也可以对任意端口做自检：

```bash
python3 install_mcp.py --check --host 172.16.12.107 --port 2102 --web 8081
```

不想注册多个 MCP 时，用 `serialctl.py --port 2102` 在 Bash 里直接操作也可以。

---
## 4. 手动注册（等价内容）

**Claude Code（用户级）**

```bash
claude mcp add serialhub -- python3 /opt/serialhub/tools/serialhub_mcp.py \
    --host 172.16.12.107 --port 2101 --web 8080
```

**Claude Code（项目级 `.mcp.json`）**

```json
{"mcpServers":{"serialhub":{"command":"python3","args":[
  "/opt/serialhub/tools/serialhub_mcp.py","--host","172.16.12.107",
  "--port","2101","--web","8080"]}}}
```

**Codex CLI（`~/.codex/config.toml`）**

```toml
[mcp_servers.serialhub]
command = "python3"
args = ["/opt/serialhub/tools/serialhub_mcp.py",
        "--host", "172.16.12.107", "--port", "2101", "--web", "8080"]
```

Windows 上如果 Python 装在 `Program Files`，路径带空格，TOML 里用双反斜杠：

```toml
command = "C:\\Program Files\\Python312\\python.exe"
args = ["C:\\serialhub\\tools\\serialhub_mcp.py", "--host", "172.16.12.107"]
```

---

## 5. 提供哪些工具

| 工具 | 参数 | 说明 |
|---|---|---|
| `serial_ports` | – | 列出所有端口（来自 `/api/ports`）：名称、串口参数、TCP/Web、是否运行 |
| `serial_status` | `port?` | 串口名/波特率、是否连通、客户端数（JSON）；`port="all"` 返回全部 |
| `serial_read` | `port?`、`seconds`、`max_bytes`、`strip_ansi` | 读接下来 N 秒板卡输出（**不含历史**） |
| `serial_write` | `port?`、`data`、`encoding`(ascii/hex)、`append_crlf`、`wait` | 发数据；`encoding=hex` 可发原始字节（`03`=Ctrl+C） |
| `serial_expect` | `port?`、`pattern`、`timeout`、`send`、`regex`、`strip_ansi` | **推荐**：发指令并等待提示符，超时也回传已收到的输出 |

> `port?` 指的是端口名（`com1`/`com2`…），省略时用第一个；用 `serial_ports` 先确认。

---

## 6. 和 Agent 怎么说

注册好之后，直接说人话即可：

- "看看板卡现在在输出什么" → `serial_read(seconds=3)`
- "登录板卡，用户名 root" → `serial_expect("login:")` → `serial_expect("Password:", send="root")`
- "在板卡上执行 `uname -a`" → `serial_expect("#", send="uname -a", timeout=10)`
- "板卡卡住了，发个 Ctrl+C" → `serial_write(data="03", encoding="hex", append_crlf=false)`
- "抓 10 秒启动日志" → `serial_read(seconds=10)`
- "看看串口代理是不是正常" → `serial_status()`
- "有哪几个串口？" → `serial_ports()`
- "在第二个口上执行 `ls`" → `serial_expect(port="com2", pattern="#", send="ls")`

推荐让 Agent 养成顺序：**ports → status → read（看现状）→ expect（交互）**。

---

## 7. 没有 MCP 时的替代：命令行

同一个目录下的 `serialctl.py` 可直接被 Bash 工具调用：

```bash
python3 serialctl.py --host 172.16.12.107 ports            # 所有端口
python3 serialctl.py --host 172.16.12.107 status
python3 serialctl.py --host 172.16.12.107 --port 2102 status   # 指定第二个口
python3 serialctl.py --host 172.16.12.107 read --seconds 5
python3 serialctl.py --host 172.16.12.107 expect "login:" --timeout 20
python3 serialctl.py --host 172.16.12.107 expect "#" --send "id" --timeout 5
python3 serialctl.py --host 172.16.12.107 write "AT+VERSION?"
python3 serialctl.py --host 172.16.12.107 write 03 --hex --no-crlf    # Ctrl+C
```

退出码：`0` 成功/匹配，`2` 超时未匹配，`3` 连不上，`4` 用法错误。

---

## 8. 注意事项（很重要）

1. **没有历史回放**：`serial_read` 只包含连接之后的输出。想看之前的内容，让用户打开
   Web 监控页 `http://<调试电脑>:8080/`。
2. **串口是共享的**：网页、面板、别的 Agent 都在同一条串口上。**一次只跑一条交互**，
   别并发发命令，否则输出会互相穿插。
3. **优先用 `serial_expect`**：超时会带回屏幕内容，比盲发再 `read` 更可靠。
4. **破坏性命令要确认**：`reboot`、烧写、格式化、`rm -rf`，除非用户明确要求不要发。
5. **波特率不用设**：由调试电脑上的 SerialHub 决定，客户端不参与。
6. **ANSI**：工具默认剥离控制序列；需要原始输出时传 `strip_ansi=false`。

---

## 9. 更新与卸载

```bash
# 更新：覆盖 tools 目录后重新跑安装器即可（幂等）
python3 install_mcp.py --host 172.16.12.107

# 卸载
python3 install_mcp.py --uninstall
```

---

## 10. 常见问题

| 现象 | 原因 / 处理 |
|---|---|
| `--check` 报 TCP FAILED | 端口没启动（让用户在面板点「启动选中」或「全部启动」）、IP 写错、或防火墙没放行 2101-2200 |
| `--check` 的 HTTP 失败但 TCP ok | Web 网关没起来（`[web] enabled=0` 或 8080 被占）；串口功能不受影响 |
| `claude mcp add` 找不到 `claude` | 没装 Claude Code CLI；用 §4 的 `.mcp.json` 方式 |
| Agent 说工具不存在 | 注册后需要重启 Agent 会话（MCP 在启动时加载） |
| `serial_read` 一直空 | 板卡没输出，或波特率不对（看 `serial_status` 里的 `serial`） |
| 发送成功但没反应 | 指令没带回车；`serial_write` 默认加 CRLF，`encoding=hex` 时不会 |
| `expect` 一直超时 | 板卡停在别处；先 `serial_read` 抓当前画面再判断 |

---

## 11. 安全提示

- MCP 工具**没有鉴权**：能访问调试电脑 2101 的人就能操作板卡。只在可信内网使用。
- 不要把 2101/8080 暴露到公网。
- 需要隔离时，在调试电脑上用防火墙限制来源 IP（`netsh advfirewall` 或安全组）。
