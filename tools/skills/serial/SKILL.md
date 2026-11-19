---
name: serial
description: 通过 SerialHub 访问调试板卡的串口 —— 读启动日志、发指令、等待提示符（login:/Password:/OK/#）。当任务涉及“看板卡串口输出”“登录板卡”“发 AT 指令”“抓启动日志”“串口命令执行”时使用。
---

# 通过 SerialHub 操作板卡串口

SerialHub 运行在办公电脑上，独占打开板卡的 COM 口，并把数据广播到 TCP。
本 skill 让 agent 通过 MCP 工具（或命令行）读写这个串口。

## 工具（MCP server: `serialhub`）

| 工具 | 用途 |
|---|---|
| `serial_status` | 查代理状态：串口、波特率、是否连通（JSON） |
| `serial_read(seconds, max_bytes)` | 读接下来 N 秒板卡的输出（不含历史） |
| `serial_write(data, encoding, append_crlf, wait)` | 发数据；`encoding="hex"` 可发原始字节（如 `03`=Ctrl+C） |
| `serial_expect(pattern, timeout, send, regex)` | **最常用**：发指令并等待期望文本出现 |

## 标准流程

1. `serial_status` → 确认 `upstream: true`，看清 `serial`（如 `COM1 115200 8n1`）。
2. `serial_read(seconds=3)` → 先看看板卡现在在输出什么。
3. 需要交互时（登录、U-Boot、shell）：
   - `serial_expect(pattern="login:", timeout=20)`
   - `serial_expect(pattern="Password:", send="root")`
   - `serial_expect(pattern=[#\$] , regex=true, send="<密码>")`
4. 执行命令：
   - 短命令：`serial_write("uname -a", wait=2)`
   - 需要确认完成：`serial_expect(pattern="#", send="dmesg | tail -20", timeout=10)`

## 注意事项

- **没有历史回放**：`serial_read` 只包含连接之后的输出。要看之前的内容，让用户打开 Web 监控页
  `http://<代理IP>:8080/`（支持终端模式、历史 8KB）。
- **一次只做一件事**：串口是共享、慢速的；不要并发发多条交互命令。
- **超时不是失败**：`serial_expect` 超时会返回已收到的全部输出，先读输出判断板卡停在哪一步
  （比如卡在 U-Boot、内核 panic、登录提示变了），再决定下一步。
- **输出会被分片**：`serial_read` 时间短可能只拿到半行，必要时延长 seconds 或多次读取。
- **破坏性操作要确认**：`reboot`、烧写、格式化、`rm -rf` 之类，除非用户明确要求，不要发。
- **波特率不用管**：由服务端串口设置决定；客户端只管收发字节。
- **ANSI**：工具默认已剥离控制序列；需要原始输出时传 `strip_ansi=false`。

## 没有 MCP 时的替代（Bash 工具）

```bash
# 状态
python3 tools/serialctl.py --host 172.16.12.107 status
# 读 5 秒
python3 tools/serialctl.py --host 172.16.12.107 read --seconds 5
# 发一行（自动 CRLF）
python3 tools/serialctl.py --host 172.16.12.107 write "AT+VERSION?"
# 发指令并等结果（退出码 0=匹配，2=超时）
python3 tools/serialctl.py --host 172.16.12.107 expect "login:" --timeout 20
python3 tools/serialctl.py --host 172.16.12.107 expect "#" --send "id" --timeout 5
# 发 Control-C（0x03）
python3 tools/serialctl.py --host 172.16.12.107 write 03 --hex --no-crlf
```

## 常见故障

| 现象 | 原因 / 处理 |
|---|---|
| `serial_status` 报连接失败 | 代理没启动（用户需要在面板点「启动代理」），或 IP/端口不对 |
| `serial_read` 一直没数据 | 板卡没输出，或波特率不匹配（看 status 里的串口参数） |
| 发送成功但没反应 | 指令没加回车；`serial_write` 默认会加 CRLF，HEX 模式不会 |
| `expect` 一直超时 | 板卡停在别处；用 `serial_read` 抓当前屏幕再判断 |
