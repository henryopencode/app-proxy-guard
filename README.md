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
