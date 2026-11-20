---
name: serial
description: 通过 SerialHub 访问调试板卡的串口 —— 列出端口、读启动日志、发指令、等待提示符（login:/Password:/OK/#）。当任务涉及“看板卡串口输出”“登录板卡”“发 AT 指令”“抓启动日志”“串口命令执行”“多个串口”时使用。
---

# 通过 SerialHub 操作板卡串口

SerialHub 运行在调试电脑上，独占打开板卡的 COM 口，把数据广播到 TCP（每个端口一个 TCP 端口），
并提供网页监控。本 skill 让 agent 通过 MCP 工具（或命令行）读写串口。

一台调试机可能有多个口（COM7、COM12…），每个口有自己的 TCP/Web 端口。

## 工具（MCP server: `serialhub`）

| 工具 | 用途 |
|---|---|
| `serial_ports()` | **先查**：列出所有配置好的串口（名称/串口参数/TCP/Web/是否运行），多串口时确认 `port` 该填什么 |
| `serial_status(port?)` | 代理状态：串口、波特率、上游是否连通、客户端数（JSON）；`port="all"` 看全部 |
| `serial_read(port?, seconds, max_bytes)` | 读接下来 N 秒板卡的输出（不含历史） |
| `serial_write(port?, data, encoding, append_crlf, wait)` | 发数据；`encoding="hex"` 发原始字节（如 `03`=Ctrl+C） |
| `serial_expect(port?, pattern, timeout, send, regex)` | **最常用**：发指令并等待期望文本出现 |

`port` 是端口名（如 `com1` / `com2`），省略时用第一个；有个 `serial_ports` 就能确认。

## 标准流程

1. `serial_ports()` → 确认有哪些口、哪个在运行。
2. `serial_status(port=...)` → 确认 `upstream: true`，看清 `serial`（如 `COM7 115200 8n1`）。
3. `serial_read(port=..., seconds=3)` → 先看看板卡现在在输出什么。
4. 需要交互时（登录、U-Boot、shell）：
   - `serial_expect("login:", timeout=20)`
   - `serial_expect("Password:", send="root")`
   - `serial_expect("[#\\$]", regex=true, send="<密码>")`
5. 执行命令：
   - 短命令：`serial_write("uname -a", wait=2)`
   - 需要确认完成：`serial_expect("#", send="dmesg | tail -20", timeout=10)`

## 注意事项

- **没有历史回放**：`serial_read` 只包含连接之后的输出。要看之前的内容，让用户打开
  Web 监控页（面板上直接点「复制地址」，或 `http://<代理IP>:8080/`），总览页是 `/hub.html`。
- **串口共享**：网页、面板、别的 agent 都在这条串口上。一次只跑一条交互，不要并发。
- **超时不是失败**：`serial_expect` 超时会返回已收到的输出，先判断板卡停在哪一步再决定下一步。
- **输出会被分片**：时间短可能只拿到半行，必要时延长 `seconds` 或多次读取。
- **破坏性操作要确认**：`reboot`、烧写、格式化、`rm -rf`，除非用户明确要求，不要发。
- **波特率由服务端决定**，客户端只收发字节。
- **ANSI**：默认已剥离；需要原始输出传 `strip_ansi=false`。
- **令牌**：如果网关启用了令牌，注册 MCP 时要带 `--token`，否则会 401。

## 没有 MCP 时的替代（Bash 工具）

```bash
S="python3 tools/serialctl.py --host 172.16.12.107"
$S ports                      # 列出所有端口（来自 /api/ports）
$S status                     # 默认端口状态
$S --port 2102 status         # 第二个口
$S read --seconds 5
$S write "AT+VERSION?"
$S expect "login:" --timeout 20
$S expect "#" --send "id" --timeout 5
$S write 03 --hex --no-crlf   # Ctrl+C
```

退出码：`0` 成功/匹配，`2` 超时未匹配，`3` 连不上（含未授权）。

## 常见故障

| 现象 | 原因 / 处理 |
|---|---|
| 工具报连接失败 | 端口没启动（用户在面板点「启动选中」/「全部启动」），或 IP/端口不对；先 `serial_ports` 看 `running` |
| `serial_read` 一直没数据 | 板卡没输出，或波特率不匹配（看 status 里的串口参数） |
| 发送成功但没反应 | 指令没加回车；`serial_write` 默认加 CRLF，HEX 模式不会 |
| `expect` 一直超时 | 板卡停在别处；用 `serial_read` 抓当前屏幕再判断 |
| 401 / Unauthorized | 网关开了令牌，给 `install_mcp.py` 或 MCP 加 `--token` |
| 面板显示乱/配置不对 | 让用户看面板「操作日志」页签或 `logs\panel-actions.log`（记录每次选择/启动/保存） |
