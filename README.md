# 应用代理守护

## Antigravity

从「应用程序」打开 **Antigravity**。代理监控会在登录后后台运行。把鼠标移到任一屏幕右边缘上方约三分之一处的盾牌，面板就会展开，离开盾牌和面板后收起。也可从菜单栏盾牌临时打开。菜单里的「开机自启」可以随时关闭或重新开启。

面板顶部显示「代理监控」整体保护状态，下方按「受保护应用」（独立卡片展示各应用状态、专用出口、节点与连接数）和「全局出口」分层展示，便于后续扩展更多受保护应用。应用正常受保护运行时卡片保持精简，仅在未运行（「启动」）、未受保护启动（「保护重启」）或出口 IP 变更（「确认新 IP」）时出现对应操作按钮。点击 IP 右边的图标可复制地址。

Antigravity 通过独立 TUN 固定使用 **马来高倍家宽01 3x流量**，默认仅锁定专用节点与马来西亚地区（`pinIP: false`），同地区内动态更换 IP 会自动放行不断网。出口地区不再是马来西亚或专用 TUN 不可用时会立即断网；出口探测偶发超时支持连续 2 次失败后再断网（防抖），避免单次网络波动误断。断网时监控会弹出并发出提示音，面板将最近一次确认的出口 IP 标为「上次确认」，全局代理照常运行。

如果未来有使用静态独享 IP 的应用需要在换 IP 时强制断网确认，可在对应 `monitor.json` 中将 `"pinIP"` 设为 `true`，届时出口 IP 变化会断网并需在监控内点击「确认新 IP」。这项保护会定期探测出口，也不接管在受保护入口之外单独打开的应用。

监控会将探测和连接状态变化写入 macOS 日志，不记录 IP 地址。排查偶发变化时可运行：

```sh
log show --last 1h --predicate 'subsystem == "local.myaccont.route-monitor" AND category == "health"'
```

## 构建

在项目目录使用 Xcode 的 Swift 编译器，构建适用于 macOS 14 及更高版本的 Apple Silicon 应用。

```sh
mkdir -p build
xcrun swiftc -target arm64-apple-macos14.0 -parse-as-library -O RouteMonitor.swift RouteShelf.swift EdgeShelf.swift -o build/RouteMonitor
xcrun swiftc -target arm64-apple-macos14.0 -parse-as-library -O AntigravityLauncher.swift -o build/AntigravityLauncher
```

`install.py` 用以上二进制文件打包启动器和监控，读取 `~/Library/Application Support/AntigravityTunnel` 中已有的专用 TUN 配置。早期的分流规则和沙盒试验保存在 `experiments/`。

已有保护安装时，可分别更新代理监控、保护启动器或专用线路守护。更新监控会重启监控，并把打包好的应用导出到 `outputs/`。

```sh
/Library/Frameworks/Python.framework/Versions/3.11/bin/python3 install.py --update-monitor
/Library/Frameworks/Python.framework/Versions/3.11/bin/python3 install.py --update-launcher
/Library/Frameworks/Python.framework/Versions/3.11/bin/python3 install.py --update-guard
```

## 恢复

需要恢复安装前的启动方式时，先退出 Antigravity，再从项目目录执行以下命令。

```sh
/Library/Frameworks/Python.framework/Versions/3.11/bin/python3 install.py --restore
```

---

## Windows 支持

本项目现已提供原生 Windows 10/11 实现（`windows/`），使用系统自带的 `.NET Framework 4.x`（`csc.exe` + WPF）直接编译，**无需安装 Python、Node.js 或 .NET SDK**，也无需管理员权限或额外安装虚拟网卡驱动。

### Windows 实现机制

- **独立节点隔离**：`TunnelGuard.exe` 启动独立的 `verge-mihomo.exe`（或 `mihomo.exe`）子进程，自动侦测当前活跃的物理网卡（如 `WLAN 2` / 以太网）并通过 `interface-name` 直连专用节点，即使系统同时开启 Clash Verge / Clash Party 的全局 TUN（含 `strict-route`）与系统代理也能完全绕开、互不干扰；物理网卡切换时自动热切换。
- **Fail-Closed 守护中继**：在 `127.0.0.1:17924` 提供本地中继，定期通过 Cloudflare trace 探测专用出口；地区不符、线路异常或连续 2 次探测失败时立即强断全部活跃连接并弹出告警。默认 `pinIP: false`（同地区动态换 IP 自动放行），在 `%LOCALAPPDATA%\AntigravityTunnel\monitor.json` 设为 `true` 时切换为单 IP 锁定确认模式。
- **右侧边缘悬浮监控与托盘**：`RouteMonitor.exe` 完整还原 macOS 版的右侧边缘盾牌悬停面板（支持多显示器、Per-Monitor DPI 缩放、深浅色主题跟随系统、开机自启切换、实时连接数审计、一键「启动」/「保护重启」/「确认新 IP」与 IP 复制）。
- **受保护启动入口**：`AntigravityLauncher.exe` 接管桌面、开始菜单、任务栏的 `Antigravity` 快捷方式及 `antigravity://` 协议，未走保护入口启动的实例会被监控自动标为「未受保护」并支持一键保护重启。

### Windows 构建与安装

在项目目录使用 PowerShell 运行：

```powershell
# 一键编译并安装（自动识别 Antigravity、Clash Verge/Party 及专用节点）
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1

# 如需指定节点或国家代码（默认匹配「马来高倍家宽01 3x流量」与 MY）
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -Node "🇲🇾 马来高倍家宽01 3x流量" -Country MY

# 仅编译（输出到 build\windows\）
powershell -ExecutionPolicy Bypass -File .\windows\build.ps1
```

### Windows 更新、节点同步与恢复

```powershell
# 分别更新监控、启动器或守护服务
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -UpdateMonitor
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -UpdateLauncher
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -UpdateGuard

# 订阅更新后重新从 Clash 配置同步专用节点信息
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -SyncNode

# 查看当前运行状态
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -Status

# 恢复原始快捷方式与协议并停止守护
powershell -ExecutionPolicy Bypass -File .\windows\install.ps1 -Restore
```

Windows 日志保存在 `%LOCALAPPDATA%\AntigravityTunnel\logs\`（同样不记录出口 IP 地址），也可在系统托盘右键菜单点击「打开日志目录」查看。

### Hyper-V 虚拟机全机隔离保护（无 NAT 物理断流 + 透明转发）

如需让 Hyper-V 虚拟机同样锁定专用节点、断网即全机断开且绝不回退宿主机全局网络：

1. **宿主机一键配置**（会请求一次 UAC 管理员权限，创建无 NAT 内部虚拟交换机 `ProxyGuard Switch` (`172.29.99.1/24`)、添加定向防火墙规则、切换虚拟机网卡，并在代理监控面板自动增加 Hyper-V 卡片）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\windows\setup-hyperv.ps1
   ```
2. **虚拟机内一次性启用全机透明转发**：
   宿主机脚本会自动尝试通过 Hyper-V 来宾服务将安装包推送到虚拟机内 `C:\AppProxyGuardVM\`（若未自动推送，可将宿主机 `%LOCALAPPDATA%\AntigravityTunnel\vm-guest\` 复制进虚拟机），然后在虚拟机内双击 **`安装虚拟机代理.bat`** 即可配置无网关静态 IP（`172.29.99.10/24`）并注册开机自启透明 TUN 转发。
3. **恢复 Hyper-V 原始网络**：
   - 虚拟机内双击 `恢复虚拟机网络.bat`
   - 宿主机运行：`powershell -ExecutionPolicy Bypass -File .\windows\setup-hyperv.ps1 -Restore`
