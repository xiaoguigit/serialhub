# SerialHub —— 串口网络代理 + 浏览器监控（Windows）

[![windows](https://github.com/xiaoguigit/serialhub/actions/workflows/windows.yml/badge.svg)](https://github.com/xiaoguigit/serialhub/actions/workflows/windows.yml)

把本机串口（默认 `COM1`）**独占打开**，通过 TCP 提供给局域网内的其他电脑 / 服务器：
任何客户端都能**实时收到串口数据**，也能**向串口写数据**；数据在串口和所有客户端之间双向广播。
另外自带一个**浏览器监控页**，本机或任何一台客户机打开网址就能看收发数据、直接发包。

![浏览器监控](docs/monitor.png)

```
                        ┌──────────────── 本机 172.16.12.107 ────────────────┐
  浏览器（任意设备）──────┤  :8080  serialweb ──┐                              │
  Linux 服务器 ──────────┤  :2101  hub4com ◄───┴──► COM1（独占）──► 板卡/设备    │
  Windows PC ───────────┤                                                    │
                        └────────────────────────────────────────────────────┘
```

---

---

## 快速开始（控制面板，推荐）

双击桌面 **SerialHub 串口代理**（或 `C:\serialhub\SerialHub.exe`）。

> 在新电脑上部署：运行 `dist\SerialHub-Setup-1.0.0.exe`，中文向导里选安装目录和附加任务即可（见 §11）。

<img src="assets/serialhub-256.png" width="72" align="right" alt="SerialHub 图标">

> 图标由 `assets\make_icon.py` 用 Pillow 生成（多尺寸 16–256，BMP 帧保证兼容），
> 修改配色后重跑脚本 → `.\release.ps1` 即自动更新 exe、安装包和网页 favicon。

![控制面板](docs/control-panel-running.png)

1. **端口列表**：一行一个串口。点一行 = 选中并切换监视；`新增` 自动挑本机空闲串口；
   `删除` 移除配置。串口名后带 `⚠` 表示本机当前没检测到这个口。
2. **编辑端口…**：主界面**不可直接改配置**，所有参数（串口/波特率/数据位/校验/停止位/流控/TCP/Web）
   都在这个对话框里改，确定后立即保存；若该口正在运行会自动重启。
3. **启动选中 / 全部启动**：独占打开串口并起监控页；状态列显示 `运行中 · PID · web 端口`。
4. **停止选中 / 全部停止**：立刻结束对应进程并**释放 COM 口**，本地串口助手 / SecureCRT / Vivado 马上能打开。
5. **Web 地址行**：显示当前端口的监控地址，`复制地址`（Ctrl+Shift+C）或 `打开`（Ctrl+Shift+O）。
6. 关闭窗口时如果还有端口在跑，会询问一次，选「是」则停止并释放。

下方「监视」区分三个页签：

- **串口数据**：面板通过网关的 SSE 订阅，把选中端口的收发画成**终端画面**（不是纯文本），
  不需要开浏览器也能看；断线重连会自动清屏并标记。
- **运行日志**：hub4com 的连接/断开、错误等诊断信息（已过滤掉客户端正常断开产生的 `ERROR 64` 噪声）。
- **操作日志**：你在面板里做的每一步（选择端口 / 启动 / 停止 / 重启 / 保存前后对比 / 切换监视 / 复制地址），
  同时写 `logs\panel-actions.log`；遇到"显示怪、状态不对"先看这里。
- **键盘直通**（串口数据页签底部）：和网页终端一样，**点一下输入框（或数据区）就能直接打字**，
  每敲一个键立即发一个字节，不需要任何开关、也不用按回车：
  字母/数字/符号（UTF-8）、Enter=`0D`、Backspace=`7F`、**Tab=`09`**、Esc=`1B`、
  方向键=`ESC[A/B/C/D`、Home/End/Ins/Del 标准序列、Ctrl+A~Z=`01~1A`。
- 旁边一排 **Ctrl+C / Ctrl+D / Esc / Tab / BS / ↑ / ↓ / Enter** 按钮，鼠标点一下即发对应按键，不用切键盘。
- **退格码可选**：顶部 `BS=08` 勾选框。默认 Backspace 发 `0x7F`，如果你的板卡 `stty -a` 显示
  `erase = ^H`，勾上它改发 `0x08`，否则设备会把 `0x7F` 当成普通字符回显成 `^?`。
- 每次发送都会记到 `logs\panel-send.log`（时间 + 十六进制），排查键位问题时直接看这个文件。
- **导出日志**：工具条上的「导出日志…」把当前端口收到的数据写文件，三种格式（纯文本 / 带时间戳 / 原始字节）。
  自动化时可以设 `SERIALHUB_EXPORT=<路径>` 和 `SERIALHUB_EXPORT_MODE=1|2|3`，点按钮就直接写文件、不弹对话框。
- **暂停显示**：数据页签的「暂停显示」冻结画面（数据继续进缓冲），再点「继续显示」按缓冲重建最新画面；
  单片机高速输出时可以先暂停再慢慢看。
- **串口静默告警**：端口处于运行中但连续 30 秒没有收到数据时，会写入操作日志与事件日志，
  数据恢复后自动清除；状态列显示「静默 Ns」，便于区分“页面卡住”和“串口没数据”。
- **串口缺失/端口占用提示**：COM 口被拔掉或不存在时串口列显示 `⚠`、状态列提示「串口 COMx 不存在」；
  启动前发现 TCP/Web 端口被其他程序占用会直接显示占用进程与 PID，不再反复重启。
- **过滤高亮**：数据页签的「过滤」输入框会高亮所有匹配文字并显示匹配数量（不区分大小写），
  适合在长日志里定位关键字。
- **高频不卡**：网关数据在后台线程合并成批再刷新界面（不再每个 64 字节触发一次重绘/布局），
  历史缓冲改为 O(1) 出队 + 分批裁剪，长时间高速输出也不会越跑越卡。
- **HEX 显示与发送**：数据页签的 `HEX` 开关按 16 字节/行显示，带偏移和 ASCII 列；
  发送框勾 `HEX` 后输入 `AA 55 01` / `0xAA,0x55`，按 Enter 发送原始字节。
  关闭 HEX 显示后回到终端画面，期间收到的数据不会丢。
- 勾「本地回显」可看到自己发出的数据（设备本身也回显时会重复，按需使用）。
- 数据页签默认只显示**串口收到的数据（RX）**；勾「显示 TX」才会把任意客户端发往串口的数据也列出来
  （面板通过网关的 SSE 订阅，能区分 RX/TX，所以不会出现"每个字母两次"的重影）。
- 数据页签是**真正的终端画面**（和网页终端同一套 VT100 逻辑）：`top`、`vi`、bash 补全列表、
  退格重绘都会原地刷新，不会再看到 `ESC` 序列被渲染成 `.` 之类的乱码。
- **终端配色**：面板终端解析 ANSI SGR，支持 16 色、256 色、真彩色与粗体/下划线/反显，
  回滚历史保留颜色；过滤高亮可叠加。
  改色：编辑 `etc\serialhub.ini` 的 `[colors]`，`ansi0..ansi15=RRGGBB`（0–7 普通、8–15 亮色），
  保存后重启面板生效。

> 面板的数据页签依赖 Web 网关（8080）；若在 `serialhub.ini` 里把 `[web] enabled` 设为 0，
> 面板会一直显示"重连中"，此时请改用「运行日志」页签。

![面板的串口数据页签](docs/panel-data.png)

设置会写回 `etc\serialhub.ini`，下次打开自动带出。

命令行等价物（可做快捷方式）：

```bat
C:\serialhub\SerialHub.exe                 :: 打开面板
C:\serialhub\SerialHub.exe --start         :: 用上次的设置直接启动
C:\serialhub\SerialHub.exe --start --port COM3 --baud 9600
C:\serialhub\SerialHub.exe --stop          :: 立即停止并释放串口
```

> 出厂状态是**手动模式**：开机不自动启动，串口默认空闲。
> 需要恢复"开机常驻"时执行 `.\serialhub.ps1 autostart on`，再关掉用 `autostart off`。

---
## 0. 多串口（一台调试机，多个 COM 口）

一台调试机往往同时接板卡 A（COM7）、板卡 B（COM12）…… SerialHub 的做法是**一个端口一条管线**：

```
COM7  ──hub4com──► TCP 2101 ──serialweb──► http://调试机:8080/
COM12 ──hub4com──► TCP 2102 ──serialweb──► http://调试机:8081/
```

每个端口有自己的 TCP 端口和 Web 端口，互不影响；面板统一管理启停。

**面板操作**

1. 「新增」自动**从系统实际检测到的串口里挑一个没被占用的**（不会凭空编 COM2/COM3），TCP/Web 端口取下一个空闲值；
2. 选中该行点 **「编辑端口…」** 在对话框里改串口/波特率/TCP/Web，确定后立即保存；若正在运行会自动重启该口；
2. 选中该行点「启动选中」；要全开就「全部启动」；「全部停止」把所有串口一次性释放；
3. 下方监视区**跟随选中行**：选中 COM7 就显示 COM7 的数据，可以直接打键盘；
4. 「运行日志」页签显示选中端口的 hub4com 日志。

![多串口面板](docs/panel-multi.png)

**配置文件**（`etc\serialhub.ini`，每个端口一段）

```ini
[com1]
name=COM7
port=COM7
baud=115200
tcp_port=2101
web_port=8080
slots=12

[com2]
name=COM12
port=COM12
baud=921600
tcp_port=2102
web_port=8081
```

- 段名只要以 `com` 开头即可（`com1`/`com2`/`comA`…），面板按顺序列出；
- 列表里串口名后带 `⚠` 表示这块机器当前没检测到这个口（配置仍保留，插上设备即可用）；
- `web_port=0` 表示这个口不开网页监控，只做 TCP 转发；
- 端口号建议成对递增：`2101/8080`、`2102/8081`、`2103/8082`…；
- 修改后如果是运行中的端口，需要「停止选中」再「启动选中」生效。

**防火墙**：安装包默认放行 `TCP 2101-2200` 和 `8080-8200` 两段，加端口不用再改规则。

**升级不会丢配置**：安装包只在 `etc\serialhub.ini` 不存在时写入默认模板，绿色包也不再包含
`etc` 目录；每次保存前还会备份为 `serialhub.ini.bak`。如果配置意外丢失，程序会先从
`.bak` 还原，再从 `logs\ports.json` 恢复端口列表。

**客户端怎么连**：每个端口就是一套独立的地址 —— 板卡 A 用 `172.16.12.107:2101`，
板卡 B 用 `172.16.12.107:2102`；`serialctl.py` 和 MCP 都用 `--port 2102` 指定。

> MCP 的一个 server 实例绑定一个 TCP 端口。要给 Agent 同时用两个口，
> 就注册两个 MCP（名字不同即可），例如 `serialhub_com1` / `serialhub_com2`，参数里换 `--port`。

---
## 1. 方案选型（为什么是 hub4com）

要求：Windows 原生、开源免费、独占串口、多客户端并发、广播分发、Linux/Windows 都能接。

| 候选 | 结论 |
|---|---|
| **hub4com**（com0com 项目） | ✅ 采用。Windows 原生、GPL 开源、单 exe 无运行时依赖；`CreateFile(..., share=0)` **独占**打开串口；一个监听端口可挂多个槽位（多客户端）；`--route=All:All` 天然是**广播**语义 |
| ser2net | ❌ 只支持 Linux |
| socat | ❌ 无 Windows 官方支持；TCP 侧没有广播（`broadcast` 只对 UDP 有效） |
| com2tcp | 是 hub4com 的 bat 包装，功能子集 |
| Eltima / HW VSP / VSPE | ❌ 商业收费；HW VSP 单客户端 |
| Tabby + MCP（D:\Ross） | ❌ 那是"AI Agent 通过 MCP 控制串口终端"，单会话，没有多客户端原始字节广播 |

浏览器监控页 `serialweb` 是自己写的 200 行 C#（无第三方依赖，用系统自带 `csc.exe` 编译），
因为现成方案里没有"跟着 hub4com 走、还能发数据"的页面。

> 注意：hub4com 会**独占** `COM1`。若还想让 Tabby / 串口助手 / Vivado 打开 COM1，会失败。
> 需要多程序共用时，用客户端侧的虚拟串口接进来（见 §5.3）。

---

## 2. 目录结构

```
C:\serialhub\                      ← git 仓库根目录
├─ SerialHub.exe                  控制面板（build.ps1 生成，不入库）
├─ ui\SerialHubUi.cs              面板源码（WinForms，系统自带 csc 编译）
├─ bin\hub4com.exe                串口 HUB 引擎（build.ps1 从 vendor 解出）
├─ bin\serialweb.exe              浏览器监控网关（build.ps1 生成）
├─ web\SerialWeb.cs               网关源码
├─ web\index.html                 监控页面（可直接改样式）
├─ etc\serialhub.ini              配置文件（面板会自动写回）
├─ serialhub.ps1                  命令行控制脚本（开机自启/日志/自检）
├─ clients\monitor.ps1            Windows 命令行监视（HEX+ASCII）
├─ clients\serial-bridge.ps1      Windows：TCP → 本地 COM 口
├─ build.ps1                      重新编译两个 exe
├─ packaging\                     Inno Setup 脚本与中文语言文件
├─ assets\serialhub.ico           应用图标（exe/安装包/快捷方式都用它）
├─ assets\make_icon.py            图标生成脚本（改颜色/尺寸后重跑即可）
├─ release.ps1                    生成 dist\SerialHub-<版本>-portable.zip
├─ 安装.cmd / 安装.ps1            一键安装（复制到 Program Files、快捷方式、防火墙）
├─ 卸载.cmd / 卸载.ps1            卸载
├─ VERSION                        版本号（面板标题会显示）
├─ CHANGELOG.md                   完整变更记录
├─ RELEASE_NOTES.md               面向使用者的简明版本说明
├─ vendor\hub4com-386.zip         第三方引擎原始包（离线可重建）
├─ tests\                         自检与 UI 自动化脚本
├─ docs\                          截图
├─ dist\                          打包输出（不入库）
└─ logs\                          运行日志（不入库）
```

---

## 3. 日常操作

```powershell
cd C:\serialhub

.\serialhub.ps1 status      # 进程 / 监听 / 已连客户端 / 串口参数 / 监控页
.\serialhub.ps1 start       # 启动（两个服务）
.\serialhub.ps1 stop        # 停止
.\serialhub.ps1 restart     # 改完配置后重启
.\serialhub.ps1 logs        # 跟踪串口日志（客户端连接/断开）
.\serialhub.ps1 weblog      # 跟踪监控页日志
.\serialhub.ps1 config      # 打印实际下发的命令行
```

- 默认是**手动模式**：不注册计划任务，开机不启动，串口空闲。日常直接用控制面板即可。
- `install` / `autostart on` 会注册两个计划任务（`SerialHub` + `SerialWeb`，SYSTEM、开机启动、失败每分钟重启），
  适合"这台机器就是串口服务器，必须一直在"的场景；`autostart off` 恢复手动模式。
- `start/stop/restart/install/autostart` 需要管理员权限；本机 `EnableLUA=0`，脚本**静默自动提权**，不弹框。
- `status` 不需要管理员。控制面板本身**不需要管理员**（普通用户即可开关串口）。
- 防火墙：已放行入站 **TCP 2101**（串口）和 **TCP 8080**（监控页），与是否自启无关。

---

### 3.1 面板里还有这些

| 功能 | 说明 |
|---|---|
| **重启选中** | 改完设置不用手动停再起 |
| **自动重启** | 端口进程异常退出后自动拉起，2/4/8/16/30 秒退避，连续 5 次失败才放弃（状态列显示「错误」） |
| **外部实例识别** | 用脚本/计划任务起来的端口显示「运行中（外部启动）」，停止时会按 TCP 端口找到进程杀掉 |
| **端口查重** | 保存时检查串口、TCP、Web 端口是否重复，冲突时红字提示且不写盘 |
| **流量显示** | 状态列附带 `↓RX ↑TX · 客户端数`，每 2 秒刷新 |
| **托盘** | 关闭窗口最小化到托盘；托盘菜单可显示面板 / 全部启动 / 全部停止 / 退出 |
| **双击端口行** | 直接打开该端口的监控页（带令牌） |
| **Web 地址行** | 面板直接显示选中端口的访问地址，点「复制地址」或按 **Ctrl+Shift+C** 复制到剪贴板（带令牌时自动拼上 `?token=`），按 **Ctrl+Shift+O** 打开浏览器 |
| **导出日志…** | 把面板已接收的串口数据存成文件：`文本 .log` / `带时间戳 .log` / `原始字节 .bin`。缓冲上限 8 MB（超出丢最旧的），「清空」会同时清掉导出缓冲 |

### 3.2 日志

| 文件 | 内容 |
|---|---|
| `logs\hub4com-<端口>.log` | 每个端口的引擎输出 |
| `logs\serialweb-<端口>.log` | 每个端口的 Web 网关日志 |
| `logs\events.jsonl` | 面板的结构化事件（启动/停止/重启/失败），一行一个 JSON |
| `logs\serialweb-events.jsonl` | 网关事件（监听、上游连接、发送字节数） |
| `logs\panel-send.log` | 面板发出的每个字节（排查键位问题） |

日志按 **10 MB × 3 份**自动轮转（`xxx.log` → `xxx.log.1` → `xxx.log.2`），不会无限增长。
## 4. 可视化看数据的三种方式

### 4.1 浏览器（推荐）

```
http://172.16.12.107:8080/
```

- 本机、同事的 Windows、Linux、平板、手机——只要有浏览器，**零安装**。
- 打开即显示最近 8 KB 历史数据（灰色"历史"标记），随后实时追加。
- ASCII / HEX / 双栏切换、时间戳、暂停、清空、过滤、保存日志。
- **暂停**冻结画面（数据继续接收），点「继续」按缓冲重建，适合单片机高速输出时暂停滚动。
- **过滤高亮**：过滤框支持关键词匹配，命中的文字用黄色高亮；终端视图里回车定位到第一个匹配。
  勾选「仅匹配」后终端只显示包含关键词的行，过滤框内 `Enter` / `Shift+Enter` 跳转下/上一处。
- 终端模式下**按任意按键自动滚回最新**，不用手动拖到底部。
- **终端配色**：解析 ANSI SGR，支持 16 色、256 色、真彩色与粗体/下划线/反显，
  `ls --color`、彩色提示符可直接显示（过滤时临时改为纯色高亮）。
  每个配色主题自带一套 ANSI 调色板，切换主题即切换终端配色；自定义可改
  `web\index.html` 里 `THEMES[主题].ansi` 的 16 个色值（0–7 普通、8–15 亮色）。
- **保存日志**导出的是终端渲染后的画面文本（ANSI 已解析、回车换行已处理、含回滚历史），
  可直接用文本编辑器查看；按住 `Shift` 点「保存日志」才导出原始 `HEX/ASCII` 分块转储。
- 允许多个浏览器同时看（上限 20 个连接）。
- 右上角「◧ 面板」可折叠右侧快捷指令栏，把宽度全留给日志（选择会记住）。
- **收发全广播**：任一浏览器发的数据，服务端会以 TX 事件回发给**所有**浏览器（含发送方自己），
  所以 A 电脑在页面上发的指令，B 电脑的页面里会以橙色 `TX` 出现——多台机器可以互相看到谁发了什么。

**配色主题**（右上角下拉，选择记在浏览器里；也可用网址参数直接指定，如 `?theme=dracula`）：

| 主题 | 说明 |
|---|---|
| GitHub Dark | 默认，深灰底浅字 |
| Solarized Dark / Light | 经典 Solarized 冷暖配色 |
| Dracula / Nord / Gruvbox / Monokai | 主流终端配色 |
| Tango (Linux) | Debian/Ubuntu 终端配色 |
| 高对比度 | 纯黑底 + 高饱和，强光环境用 |

![Solarized 主题](docs/monitor-solarized.png)

**快捷指令**（右侧面板）：内置 `AT`、`AT+VERSION?`、`回车`、`Ctrl+C`、`HEX 测试帧` 五条，
可新增/编辑/删除；每条记录 名称、内容、编码（ASCII/HEX）、是否追加 CRLF。
点「发送」立即下发，点「加入序列」进入下文的序列。配置存在浏览器 localStorage，刷新不丢。

**序列发送**：多步按顺序发，每步可设「该步发送后等待多少 ms」，并支持
**循环 N 轮**（0 = 无限循环）与**轮间隔**；开始/停止、运行中高亮当前步、底部显示进度。
典型用法：上电时序（拉 GPIO → 等 500ms → 发指令）、批量回归、周期性查询。

> 只想让同一条指令循环发：底部输入框勾「循环」，填间隔 ms 即可。

**显示方式**（工具栏「详细/简洁/纯文本」下拉，记在浏览器里，也可用 `?view=ts` 指定）：

| 方式 | 效果 |
|---|---|
| 详细（分块） | 每段数据一个卡片：`RX/TX` 标签 + 时间戳 + 字节数 + ASCII + HEX |
| 简洁（时间戳） | 连续文本流，每段前加 `[13:15:25.663]`，**没有** RX/TX 标签和字节数（类 SecureCRT） |
| 纯文本 | 连续文本流，连时间戳也不显示，只有 ASCII |
| **终端（全屏程序）** | 内置 VT100 模拟器 + 键盘直连：解析 `ESC[H`/`ESC[K`/`ESC[2J` 等控制序列、`\r` 回车覆盖，维护屏幕缓冲区，`top`/`htop`/`vi`/登录提示都能正常显示；**点一下画面就能直接打字** |

![简洁显示](docs/monitor-compact.png)

> 为什么需要终端模式：`top`、`htop`、`vi` 这类程序不是按行输出的，而是用"回车覆盖 + 光标定位 + 清行"
> 不断重绘屏幕。当纯文本流直接追加就会变成碎片；终端模式按真实终端的方式解释这些序列，
> 只渲染最终屏幕内容。终端保留最多 5000 行回滚缓冲，向上滚动即可回看历史；
> 回看期间新数据不会把视图拉回底部，滚回底部后自动恢复跟随。
>
> 终端模式只把**串口收到的数据（RX）**画到屏幕上，和真实串口终端一致（设备回显什么就显示什么）。
> 如果板卡不回显，勾选工具栏的「本地回显」，输入就会立刻显示在画面上。

终端里的键盘输入（点击画面获得焦点后）：

| 按键 | 发送 | 按键 | 发送 |
|---|---|---|---|
| 字母/数字/符号 | 对应字节（UTF-8） | Enter | `0x0D` |
| **Ctrl+C** | `0x03`（中断） | Ctrl+D | `0x04`（EOF） |
| Ctrl+Z | `0x1A` | Ctrl+\\ / Ctrl+] | `0x1C` / `0x1D` |
| Backspace | `0x7F` | Tab | `0x09` |
| Esc | `0x1B` | 方向键 | `ESC[A/B/C/D` |
| Home/End/Ins/Del | 标准 CSI 序列 | F1–F12 | 标准功能键序列 |
| Alt+字符 | `ESC`+字符 | 粘贴（Ctrl+Shift+V） | 整段文本（换行转 CR） |

**复制粘贴**：鼠标拖选终端文字后，用工具栏「复制」或 **Ctrl+Shift+C** 复制；
工具栏「粘贴」或 **Ctrl+Shift+V** 把剪贴板内容发送到串口（换行自动转 `CR`）。
普通 **Ctrl+C** 仍然发送中断字符 `0x03`，不占用复制快捷键。

**纯鼠标操作**：在终端里**右键**，直接出现浏览器原生菜单的「复制 / 粘贴 / 全选」，
第一次右键选「粘贴」即可发送，不需要二次右键。

> 终端文本本身是可编辑区域，浏览器才会在右键菜单里提供「粘贴」。
> 页面会拦截所有输入事件，粘贴内容只发送到串口，不会改动屏幕上的文字。
> 用工具栏「粘贴」按钮时若浏览器禁止网页读剪贴板（非 HTTPS 地址常见），
> 会提示改用右键粘贴；右键这条路始终可用。



![终端模式](docs/term-mode.png)

![Nord 主题](docs/monitor-nord.png)

### 4.1b 端口总览页（多串口推荐）

配置了多个端口后，打开 **`http://<调试机>:<任一 Web 端口>/hub.html`** 就是一张总览：
每个端口一张卡片，内嵌实时终端（`?view=term&embed=1`），点标题右侧「打开」进入单端口完整页面。

- 数据来源：面板写的 `web\ports.json`，也可通过 **`GET /api/ports`** 直接取 JSON
- 关闭网页的端口（`web_port=0`）不会出现在总览里
- 卡片上的绿点表示该端口的 TCP 是否在监听

![端口总览](docs/hub.png)

### 4.1c 访问令牌（可选）

在 `etc\serialhub.ini` 里加一段就为所有端口开启鉴权：

```ini
[hub]
token=换成你自己的随机串
```

开启后：页面、`/api/status`、`/api/send`、SSE 全部要求令牌。第一次用
`http://<调试机>:8080/?token=xxx` 打开，服务端会种一个 Cookie（按主机名，8081/8082 同样生效）；
命令行和 MCP 用 `--token xxx`。没带令牌返回 `401`。
### 4.2 本机 / Windows 命令行监视

```powershell
.\clients\monitor.ps1 -Server 172.16.12.107 -Port 2101 -Hex
```

### 4.3 现成终端软件（原始 TCP）

PuTTY / SecureCRT / MobaXterm / Xshell 都可以，连接类型选 **Raw**，
主机 `172.16.12.107`，端口 `2101`。Linux 下 `nc 172.16.12.107 2101` 也行。

---

## 5. 客户端接入（程序方式）

### 5.1 Linux（推荐：socat 变成虚拟串口）

```bash
socat pty,link=/dev/ttyHUB,raw,echo=0 tcp:172.16.12.107:2101

cat /dev/ttyHUB                         # 收
printf 'AT+VERSION?\r\n' > /dev/ttyHUB   # 发
```

### 5.2 裸 TCP（任意系统）

```python
import socket
s = socket.create_connection(("172.16.12.107", 2101))
s.sendall(b"AT+VERSION?\r\n")
print(s.recv(4096))
```

页面 API 也可以直接用：

```bash
curl http://172.16.12.107:8080/api/status
curl -X POST http://172.16.12.107:8080/api/send \
     -H "Content-Type: application/json" \
     -d '{"data":"AT+VERSION?\r\n","encoding":"ascii"}'
curl -N http://172.16.12.107:8080/api/stream      # SSE 原始流
```

### 5.3 Windows 上的老程序（串口助手 / SecureCRT / Vivado）

需要在本机造一个虚拟串口：

1. 装 [com0com](https://sourceforge.net/projects/com0com/)（免费），建一对 `COM7 <-> COM8`；
2. 运行桥接：
   ```powershell
   .\clients\serial-bridge.ps1 -ComPort COM7 -Server 172.16.12.107 -Port 2101 -Baud 115200
   ```
3. 应用程序打开 `COM8`。

---

### 5.4 AI Agent（Claude Code / Codex）

Agent 通常跑在 Linux 开发机上，只要能访问这台电脑的 2101（TCP）和 8080（HTTP）即可，
**不需要在这台电脑上装任何 Agent 运行时**。

`tools\` 里是两个零依赖的 Python 脚本（只用标准库，3.8+）：

| 文件 | 作用 |
|---|---|
| `tools\serialhub_mcp.py` | **MCP 服务器（stdio）**，暴露 5 个工具给 Agent（含端口清单） |
| `tools\serialctl.py` | 命令行客户端，脚本/无 MCP 时用 |
| `tools\skills\serial\SKILL.md` | Claude Code 技能说明（告诉 Agent 何时、怎么用） |
| `tools\MCP接入说明.md` | **随包发布的接入手册**（前置条件、注册、工具、排障），拷到 Agent 机器照着做即可 |

工具：

| 工具 | 说明 |
|---|---|
| `serial_ports()` | 列出所有端口（名称/串口参数/TCP/Web/是否运行） |
| `serial_status(port?)` | 查代理状态（串口、波特率、是否连通）；`port="all"` 看全部 |
| `serial_read(port?, seconds, max_bytes)` | 读接下来 N 秒板卡输出（无历史回放） |
| `serial_write(port?, data, encoding, append_crlf, wait)` | 发数据，`encoding=hex` 可发原始字节 |
| `serial_expect(port?, pattern, timeout, send, regex)` | 发指令并等待提示符（最常用） |

多串口时用 `--ports com1=2101:8080,com2=2102:8081` 注册一次，工具里带 `port` 选择。

**把 tools 拷到 Agent 机器**（例如 `/opt/serialhub/tools`），然后一条命令注册（推荐）：

```bash
python3 /opt/serialhub/tools/install_mcp.py --host 172.16.12.107
```

它会自动：① 检测到 `claude` 就执行 `claude mcp add serialhub ...`；② 往 `~/.codex/config.toml` 写
`[mcp_servers.serialhub]`（已存在则跳过）；③ 把 `skills/serial` 复制到 `~/.claude/skills/`；
都没有时打印可复制的片段。加 `--dry-run` 只看不动，`--uninstall` 反向卸载。

手动注册（等价内容）：

```bash
# Claude Code（用户级）
claude mcp add serialhub -- python3 /opt/serialhub/tools/serialhub_mcp.py \
    --host 172.16.12.107 --port 2101 --web 8080

# Claude Code（项目级 .mcp.json）
{"mcpServers":{"serialhub":{"command":"python3","args":[
  "/opt/serialhub/tools/serialhub_mcp.py","--host","172.16.12.107"]}}}
```

```toml
# Codex CLI: ~/.codex/config.toml
[mcp_servers.serialhub]
command = "python3"
args = ["/opt/serialhub/tools/serialhub_mcp.py",
        "--host", "172.16.12.107", "--port", "2101", "--web", "8080"]
```

安装技能（让 Agent 知道什么时候该用串口）：

```bash
mkdir -p ~/.claude/skills && cp -r /opt/serialhub/tools/skills/serial ~/.claude/skills/
```

不用 MCP 时，Agent 直接用 Bash 调 CLI（退出码：0 成功、2 超时、3 连不上）：

```bash
python3 tools/serialctl.py --host 172.16.12.107 status
python3 tools/serialctl.py --host 172.16.12.107 read --seconds 5
python3 tools/serialctl.py --host 172.16.12.107 expect "login:" --timeout 20
python3 tools/serialctl.py --host 172.16.12.107 expect "#" --send "id" --timeout 5
python3 tools/serialctl.py --host 172.16.12.107 write 03 --hex --no-crlf   # Ctrl+C
```

要点：

- 串口是**共享、慢速**资源，Agent 应一次只做一条交互，优先用 `serial_expect` 而不是盲发；
- `serial_read` 不含历史，需要历史/实时屏幕请看 Web 监控页；
- 波特率由服务端决定，Agent 侧不设置；
- 与 D:\Ross（Tabby+MCP）的区别：那套需要 Tabby 图形界面常开，这套直接对接 SerialHub，无 GUI 依赖。

---
## 6. 配置（C:\serialhub\etc\serialhub.ini）

```ini
[serial]
port=COM1
baud=115200
data=8
parity=n           ; n/o/e/m/s
stop=1
flow=none          ; none=不等 CTS（推荐）；cts=硬件流控

[net]
tcp_port=2101
max_clients=12     ; 并发槽位；本机监控页也占 1 个
bind=0.0.0.0

[web]
enabled=1          ; 0 = 关闭浏览器监控
port=8080

[log]
dir=C:\serialhub\logs
rotate_mb=10
keep=3
trace=0            ; 1=逐字节记录到 logs\trace.log（事后分析，增长快）
```

改完执行 `.\serialhub.ps1 restart` 生效。

> `flow=none` 是刻意默认的：hub4com 默认等 CTS 有效才写串口，很多调试板卡不接 CTS，
> 会出现"能收不能发"。确认板卡真做硬件流控时才改 `cts`。

---

## 7. 协议与语义

- **纯透明字节流**：无包头、无帧定界，收到什么就是串口上什么。
- **广播**：串口收到的数据发给所有已连接客户端；任一客户端写入 → 写进串口并转发给其他客户端。
- **所有客户端权限相同**（都可读写）。需要只读客户端时，可在 `Get-HubArgs` 里给指定槽位加 `--write-limit=0`。
- **槽位数**：`max_clients` 决定并发，超出的连接会被立即断开（监控页占 1 个）。
- **无鉴权、无 TLS**：只在可信内网使用，别把 2101/8080 映射到公网。

---

## 8. 故障排查

| 现象 | 原因 / 处理 |
|---|---|
| `status` 显示 hub4com NOT running | 看 `logs\hub4com.log` / `hub4com.err.log`；常见是 COM 口被别的程序占用 |
| 客户端连上就断 | 槽位满（`max_clients`）或端口未监听：`netstat -ano \| findstr :2101` |
| 能收不能发 | 板卡未接 CTS 而 `flow=cts`；改回 `flow=none` 后 `restart` |
| 监控页打不开 | `status` 看 web 那一行；`logs\serialweb.log`；端口 8080 被占用 |
| 监控页显示 hub down | 串口服务没起来，先修 2101 |
| 收不到任何数据 | 波特率/数据位/校验不匹配；先看监控页是不是本来就没数据 |
| 改了配置没生效 | 必须 `.\serialhub.ps1 restart` |
| 日志大量 `Write lost TCP(n)` | **正常**：空闲槽位丢弃数据，每 10 秒统计一次；只要客户端能收到就不用管 |
| 面板被任务管理器强杀后串口还占着 | 重新打开面板点「全部停止」，或执行 `SerialHub.exe --stop` |
| 面板提示"已经在运行" | 单实例限制：已经有一个面板开着，切到那个窗口即可 |

自检（会短暂抢占 COM1，先 `stop`）：

```powershell
.\serialhub.ps1 stop
.\tests\selftest.ps1 -Mode serial
.\serialhub.ps1 start
```

---

## 9. 已验证（本机实测）

| 项目 | 结果 |
|---|---|
| 3 客户端并发 + 互发广播 | 通过（超出槽位被拒绝） |
| 断线重连 / 重新分配槽位 | 通过 |
| COM1 独占（他进程 `Open()` 失败） | 通过 |
| 局域网 `172.16.12.107:2101` 端到端收发 | 通过 |
| 强杀 hub4com 后自愈 | 通过（约 9 秒） |
| 浏览器监控页加载 / 历史回放 | 通过（截图见 `docs\monitor.png`） |
| 浏览器发包 → 其他客户端收到 | 通过（`HELLO-FROM-WEB`） |
| 其他客户端发包 → 浏览器实时显示（SSE） | 通过（`PING-FROM-RAW-CLIENT`） |
| 面板「启动选中 / 全部启动」 | 通过（起 hub4com + serialweb，2101/8080 监听，COM1 被独占） |
| 面板「停止选中 / 全部停止」 | 通过（两进程退出，2101/8080 关闭，**COM1 立即可被其他程序打开**） |
| 面板关闭窗口时自动停止并释放 | 通过 |
| 外部启动的代理能被面板识别 | 通过（显示 PID 与客户端数） |
| 监控页快捷指令「发送」 | 通过（CDP 模拟点击，tx +4 = `AT`+CRLF） |
| 监控页序列发送（2 步 × 2 轮） | 通过（tx +68，步骤间隔与轮间隔生效，状态显示"序列完成"） |
| 快捷指令 / 序列持久化 | 通过（localStorage 中可读回） |
| 多浏览器互见 TX | 通过（A 发送 → B 的 SSE 收到 `event: tx`，页面渲染 1 条 `TX`，无重复） |
| 面板「串口数据」页签 | 通过（实时显示经过 hub 的数据，状态"已连接 · 实时显示收发"） |
| 页面简洁/纯文本显示 | 通过（连续文本流，无标签与字节数；`?view=ts` 生效） |
| 终端模式渲染 `top` | 通过（`ESC[H`+`ESC[K` 连续重绘 30 帧无残影，列对齐、光标位置正确） |
| 终端键盘输入 | 通过（Ctrl+C → tx +1 字节 `03`；`a`+Enter → +2 字节 `61 0D`） |
| 面板发送栏 | 通过（Ctrl+C 按钮 → 另一客户端收到 `03`） |

二进制：`hub4com.exe` 来自 SourceForge 官方 `hub4com-2.1.0.0-386.zip`（GPLv2），
SHA256 `98A5FFD853FEE50FF9CC54B7B8C31AC271705C873843A6BA9026C3D0A69BDAAF`；
`serialweb.exe` 由 `web\SerialWeb.cs` 用系统自带 csc 编译，可随时重编。

> 尚未验证的是"串口线上真的来字节"——需要接上板卡后看监控页。

---

## 9.5 回归测试

一条命令跑完单元 + 冒烟 + 打包检查（需要本机有可用的串口配置）：

```powershell
.\tests\run-all.ps1
```

| 步骤 | 内容 |
|---|---|
| build | 编译面板与网关 |
| ansi vectors | 15 条 VT100 用例（`tests\ansi-vectors.txt`）+ 终端回滚历史断言，C# 终端逐条比对屏幕内容 |
| local terminal scrollback | WinForms 终端滚动条与历史缓冲（`tests\local_scroll_check.cs`） |
| web terminal scrollback | 真实 Edge：默认终端视图、回滚、回看不抢位置、滚回复跟随 |
| web terminal clipboard | 真实 Edge：复制按钮、粘贴按钮、Ctrl+Shift+C/V 直达串口 |
| mcp smoke | MCP 握手、tools/list、status/expect/write |
| cli smoke | `serialctl.py` 的 status 与 write |
| package sanity | 安装包/绿色包存在，且包含 `tools\serialhub_mcp.py`、`web\hub.html` |
## 10. 版本管理（Git）

`C:\serialhub` 本身就是一个本地 git 仓库（已初始化并提交），日常改动用它留痕：

```bat
cd C:\serialhub
git status                 :: 看改了什么
git diff                   :: 看具体改动
git log --oneline          :: 历史
git add -A && git commit -m "说明"   :: 提交
git tag v1.1.0             :: 打版本标签
```

入库/不入库的约定：

| 入库 | 不入库（可再生成） |
|---|---|
| 源码（`ui\*.cs`、`web\*.cs`、`index.html`）、脚本、配置、文档、截图、`vendor\hub4com-386.zip` | `SerialHub.exe`、`bin\serialweb.exe`、`bin\hub4com.exe`（`build.ps1` 生成）、`logs\`、`dist\` |

改了源码后重新编译：

```powershell
.\build.ps1
```

> `build.ps1` 会用系统自带的 `csc.exe` 编译，并从 `vendor\hub4com-386.zip` 解出引擎，
> 所以新机器上只要有 Windows + 本仓库，就能完整重建，不依赖外网。

## 10.5 版本管理

版本号在仓库根目录的 `VERSION` 里（语义化版本：`主.次.修订`）。

```powershell
.\bump.ps1 patch        # 1.1.0 -> 1.1.1
.\bump.ps1 minor        # 1.1.0 -> 1.2.0（会在 CHANGELOG.md 顶部插入一节）
.\bump.ps1 1.4.2        # 直接指定
.\bump.ps1 minor -Tag   # 顺便提交并打 git tag v1.2.0
.\release.ps1           # 重新生成 exe、安装包、绿色包
```

构建时 `build.ps1` 会：

- 生成 `obj\VersionInfo.cs`（`AssemblyVersion` / `AssemblyFileVersion` / `AssemblyInformationalVersion`）
- 版本串形如 `1.1.0+16.d681cb6`（`+构建号.git短哈希`），写在 exe 属性、面板标题、`/api/status`、网页页脚
- 安装包文件名与 Inno 的 `AppVersion` 都取 `VERSION`

查版本：

```powershell
(Get-Item .\SerialHub.exe).VersionInfo.ProductVersion
.\bin\serialweb.exe --version
```
## 11. 打包与部署

```powershell
.\release.ps1
# 输出：
#   dist\SerialHub-Setup-1.0.0.exe          标准安装包（约 2.6 MB）
#   dist\SerialHub-1.0.0-portable.zip       绿色版（约 710 KB）
```

### 安装版（推荐给最终用户）

双击 `SerialHub-Setup-1.0.0.exe`，标准中文向导：

1. **欢迎** → 2. **选择安装目录**（默认 `C:\Program Files\SerialHub`）→
3. **附加任务**：创建桌面快捷方式（默认勾选）、开机自动启动（可选）→
4. **安装**（自动放行防火墙 TCP 2101 / 8080）→ 5. **完成**（可勾选立即运行）。

- 安装目录下的 `etc\`、`logs\` 已授权普通用户可写，面板改配置不会因权限失败；
- 卸载走「设置 → 应用 → SerialHub 串口代理」，或开始菜单里的「卸载 SerialHub」，
  会自动停进程、注销计划任务、删除防火墙规则与快捷方式；
- 安装/卸载日志：`%TEMP%\Setup Log*.txt`。

### 绿色版（免安装）

把 zip 解压到任意目录（如 `D:\Tools\SerialHub`），双击 `SerialHub.exe` 即可。
程序所有路径都相对自身目录，可放 U 盘、任意盘符，不写注册表。

> 绿色版首次在别的电脑上使用时，如局域网访问不了，双击包内的 `安装.cmd` 走一遍安装（会配置防火墙和快捷方式），
> 或手动加两条防火墙规则（见 `使用说明.txt`）。

### 构建依赖

- 编译 exe：系统自带 `csc.exe`（Windows 自带 .NET Framework），无需 SDK；
- 生成安装包：Inno Setup 6（`C:\Program Files (x86)\Inno Setup 6\ISCC.exe`）。
  没装 Inno 时 `release.ps1` 只出绿色版 zip，不会报错；
- 中文向导语言文件由 `packaging\make-isl.ps1` 从 Inno 的 `Default.isl` 生成（`packaging\ChineseSimplified.isl`）。

> 绿色版与安装版可以共存；同一时间只有一个实例能占用串口（这是设计使然）。

## 12. 卸载

```powershell
.\serialhub.ps1 uninstall                    # 停服务、删两个计划任务、删防火墙规则（文件保留）
Remove-Item C:\serialhub -Recurse -Force     # 彻底清理
```

---

## 13. 许可证

- SerialHub 自研的控制面板、Web 网关、脚本、网页、CLI、MCP、文档和测试采用 [MIT License](LICENSE)。
- 串口转发引擎 hub4com 属于 com0com 项目，Copyright (c) Vyacheslav Frolov，采用 `GPL-2.0-or-later`；MIT License 不覆盖该第三方组件。
- 第三方来源、版本、校验值和二进制再分发要求见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。发布包含 `hub4com.exe` 的安装包或绿色包时，必须同时满足 GPL 的许可证与对应源码提供要求。

## 14. 已知限制

1. hub4com 是较早期的项目（当前锁定 2.1.0.0），升级前需要重新验证串口和 TCP 广播行为。
2. Web 页面/API 支持可选 token，但原始 TCP 端口没有鉴权和 TLS；只应在可信内网使用，不要映射到公网。
3. 客户端槽位启动时固定，增减需修改配置后重启对应端口。
4. 独占串口是有意行为，与任何其他串口软件互斥。
5. 监控页每 3 秒轮询一次状态；SSE 断线会自动重连（页面显示 reconnecting）。
