#!/Library/Frameworks/Python.framework/Versions/3.11/bin/python3
"""Install or restore only Antigravity's private tunnel and launch entry."""

import datetime
import json
import os
from pathlib import Path
import plistlib
import shutil
import signal
import subprocess
import sys
import tempfile
import time


SOURCE = Path(__file__).resolve().parent
ROOT = Path.home() / "Library/Application Support/AntigravityTunnel"
SYSTEM_APP = Path("/Applications/Antigravity.app")
MONITOR = Path("/Applications/代理监控.app")
ORIGINAL = ROOT / "Original/Antigravity.app"
MONITOR_OUTPUT = SOURCE / "outputs" / MONITOR.name
LABEL = "local.myaccont.antigravity-tun"
DOMAIN = f"gui/{os.getuid()}"
LAUNCH_PLIST = Path.home() / f"Library/LaunchAgents/{LABEL}.plist"
LAUNCHER_ID = "local.myaccont.antigravity-launcher"
MONITOR_ID = "local.myaccont.route-monitor"
GOOGLE_ID = "com.google.antigravity"
STATE = ROOT / "install-state.json"
PRIVATE_FILES = ("monitor.json", "proxy.json", "tunnel_service.py")


def run(*args, check=True):
    return subprocess.run(args, check=check, text=True, capture_output=True)


def bundle_id(app):
    try:
        return plistlib.loads((app / "Contents/Info.plist").read_bytes()).get("CFBundleIdentifier")
    except (OSError, ValueError):
        return None


def running(executable):
    output = run("/bin/ps", "-axo", "pid=,comm=").stdout
    for line in output.splitlines():
        parts = line.strip().split(maxsplit=1)
        if len(parts) == 2 and parts[1] == str(executable):
            yield int(parts[0])


def require_antigravity_closed():
    for app in (SYSTEM_APP, ORIGINAL):
        if any(running(app / "Contents/MacOS/Antigravity")):
            raise RuntimeError("请先用 ⌘Q 退出 Antigravity。")


def stop_monitor():
    binary = MONITOR / "Contents/MacOS/RouteMonitor"
    for pid in running(binary):
        try:
            os.kill(pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
    for _ in range(30):
        if not any(running(binary)):
            return
        time.sleep(0.1)
    raise RuntimeError("代理监控未退出，请从菜单栏退出后重试。")


def bootout():
    run("/bin/launchctl", "bootout", f"{DOMAIN}/{LABEL}", check=False)
    for _ in range(50):
        if not (ROOT / "control.sock").exists():
            break
        time.sleep(0.1)


def bootstrap():
    run("/bin/launchctl", "bootstrap", DOMAIN, str(LAUNCH_PLIST))


def register(app):
    tool = "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister"
    run(tool, "-f", str(app), check=False)


def sign(app):
    run("/usr/bin/codesign", "--force", "--sign", "-", str(app))
    run("/usr/bin/codesign", "--verify", "--strict", str(app))


def create_monitor(stage):
    monitor = stage / MONITOR.name
    contents = monitor / "Contents"
    (contents / "MacOS").mkdir(parents=True)
    shutil.copy2(SOURCE / "build/RouteMonitor", contents / "MacOS/RouteMonitor")
    shutil.copy2(SOURCE / "RouteMonitor-Info.plist", contents / "Info.plist")
    sign(monitor)
    return monitor


def create_launcher(stage, icon_source):
    launcher = stage / "Antigravity.app"
    contents = launcher / "Contents"
    (contents / "MacOS").mkdir(parents=True)
    (contents / "Resources").mkdir()
    shutil.copy2(SOURCE / "build/AntigravityLauncher", contents / "MacOS/AntigravityLauncher")
    shutil.copy2(icon_source / "Contents/Resources/icon.icns", contents / "Resources/icon.icns")
    (contents / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleName": "Antigravity", "CFBundleDisplayName": "Antigravity",
        "CFBundleIdentifier": LAUNCHER_ID, "CFBundleExecutable": "AntigravityLauncher",
        "CFBundlePackageType": "APPL", "CFBundleIconFile": "icon.icns",
        "CFBundleVersion": "2", "CFBundleShortVersionString": "1.1",
        "LSMinimumSystemVersion": "14.0", "LSUIElement": True,
        "CFBundleDocumentTypes": [{
            "CFBundleTypeName": "Files and Folders",
            "CFBundleTypeRole": "Viewer",
            "LSHandlerRank": "Alternate",
            "LSItemContentTypes": ["public.item"],
        }],
        "CFBundleURLTypes": [{"CFBundleURLName": "Antigravity", "CFBundleTypeRole": "Viewer",
                              "CFBundleURLSchemes": ["antigravity"]}],
    }))
    sign(launcher)
    return launcher


def create_apps(stage):
    return create_launcher(stage, SYSTEM_APP), create_monitor(stage)


def export_monitor():
    MONITOR_OUTPUT.parent.mkdir(exist_ok=True)
    if MONITOR_OUTPUT.exists():
        shutil.rmtree(MONITOR_OUTPUT)
    shutil.copytree(MONITOR, MONITOR_OUTPUT, symlinks=True)


def start_monitor():
    run("/usr/bin/open", "-g", str(MONITOR))


def update_monitor():
    if bundle_id(MONITOR) != MONITOR_ID:
        raise RuntimeError("未找到现有的「代理监控」，未覆盖应用。")
    with tempfile.TemporaryDirectory(prefix=".route-monitor-", dir=MONITOR.parent) as path:
        stage = Path(path)
        monitor = create_monitor(stage)
        previous = stage / "Previous.app"
        stop_monitor()
        MONITOR.rename(previous)
        try:
            monitor.rename(MONITOR)
            register(MONITOR)
            start_monitor()
        except BaseException:
            if MONITOR.exists():
                MONITOR.rename(monitor)
            previous.rename(MONITOR)
            register(MONITOR)
            start_monitor()
            raise
    export_monitor()
    print("代理监控已更新。")


def update_launcher():
    if bundle_id(SYSTEM_APP) != LAUNCHER_ID:
        raise RuntimeError("未找到现有的 Antigravity 保护启动器，未覆盖应用。")
    with tempfile.TemporaryDirectory(prefix=".antigravity-launcher-", dir=SYSTEM_APP.parent) as path:
        stage = Path(path)
        launcher = create_launcher(stage, SYSTEM_APP)
        previous = stage / "Previous.app"
        SYSTEM_APP.rename(previous)
        try:
            launcher.rename(SYSTEM_APP)
            register(SYSTEM_APP)
        except BaseException:
            if SYSTEM_APP.exists():
                SYSTEM_APP.rename(launcher)
            previous.rename(SYSTEM_APP)
            register(SYSTEM_APP)
            raise
    print("Antigravity 保护启动器已更新。")


def update_guard():
    monitor_path = ROOT / "monitor.json"
    if not monitor_path.is_file() or not LAUNCH_PLIST.is_file():
        raise RuntimeError("未找到现有的专用线路配置，无法更新守护服务。")
    settings = json.loads(monitor_path.read_bytes())
    settings["pinIP"] = False
    settings.setdefault("country", "MY")
    tmp = monitor_path.with_suffix(".tmp")
    tmp.write_text(json.dumps(settings, ensure_ascii=False, indent=2) + "\n")
    tmp.replace(monitor_path)
    for name in ("route_guard.py", "tunnel_service.py"):
        shutil.copy2(SOURCE / name, ROOT / name)
    if not settings["pinIP"]:
        for name in ("pinned-ip.json", "accept-ip.json"):
            (ROOT / name).unlink(missing_ok=True)
    restarted_at = time.time()
    bootout()
    bootstrap()
    status_path = ROOT / "guard-status.json"
    for _ in range(100):
        try:
            record = json.loads(status_path.read_bytes())
            if record.get("observedAt", 0) >= restarted_at and record.get("state") == "ready":
                print("专用线路守护已更新并恢复就绪。")
                return
        except (OSError, ValueError):
            pass
        time.sleep(0.2)
    print("专用线路守护已重启，请通过代理监控确认出口状态。")


def restore(backup):
    if ORIGINAL.is_dir() and SYSTEM_APP.exists() and bundle_id(SYSTEM_APP) != LAUNCHER_ID:
        raise RuntimeError("「应用程序」已有另一份 Antigravity，未覆盖。")
    stop_monitor()
    if bundle_id(MONITOR) == MONITOR_ID:
        info = plistlib.loads((MONITOR / "Contents/Info.plist").read_bytes())
        if info.get("LSUIElement"):
            result = run(str(MONITOR / "Contents/MacOS/RouteMonitor"), "--unregister-login", check=False)
            if result.returncode:
                print("请在系统设置的「登录项」中关闭代理监控。", file=sys.stderr)
    bootout()
    if ORIGINAL.is_dir():
        if SYSTEM_APP.exists():
            SYSTEM_APP.rename(backup / "Antigravity launcher.app")
        ORIGINAL.rename(SYSTEM_APP)
        register(SYSTEM_APP)
    if (backup / MONITOR.name).exists():
        if MONITOR.exists():
            MONITOR.rename(backup / "代理监控（保护版）.app")
        (backup / MONITOR.name).rename(MONITOR)
        register(MONITOR)
    for name in PRIVATE_FILES:
        shutil.copy2(backup / name, ROOT / name)
    for name in ("route_guard.py", "guard-status.json", "accept-ip.json", "pinned-ip.json"):
        (ROOT / name).unlink(missing_ok=True)
    bootstrap()
    STATE.unlink(missing_ok=True)


def install():
    if bundle_id(SYSTEM_APP) != GOOGLE_ID or ORIGINAL.exists() or STATE.exists():
        raise RuntimeError("当前 Antigravity 安装状态与预期不符，未覆盖原应用。")
    run("/usr/bin/codesign", "--verify", "--strict", str(SYSTEM_APP))
    settings = json.loads((ROOT / "monitor.json").read_bytes())
    proxy = json.loads((ROOT / "proxy.json").read_bytes())
    listeners = proxy.get("listeners", [])
    if len(listeners) != 1 or listeners[0]["port"] != settings["port"]:
        raise RuntimeError("专用 TUN 端口与预期不符，未套用配置。")
    settings.update(port=17925, relayPort=17924, pinIP=False, country=settings.get("country", "MY"))
    listeners[0]["port"] = settings["port"]
    with tempfile.TemporaryDirectory(prefix="route-protection-", dir=ROOT) as path:
        stage = Path(path)
        launcher, monitor = create_apps(stage)
        for name, data in (("monitor.json", settings), ("proxy.json", proxy)):
            (stage / name).write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n")
        core = "/Applications/Clash Party.app/Contents/Resources/sidecar/mihomo"
        run(core, "-t", "-d", str(stage), "-f", str(stage / "proxy.json"))

        require_antigravity_closed()
        backup = ROOT / ("Backup-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
        backup.mkdir(mode=0o700)
        for name in PRIVATE_FILES:
            shutil.copy2(ROOT / name, backup / name)
        ORIGINAL.parent.mkdir(mode=0o700, exist_ok=True)
        (ORIGINAL.parent / ".metadata_never_index").touch()
        stop_monitor()
        bootout()
        try:
            for name in ("monitor.json", "proxy.json"):
                (stage / name).replace(ROOT / name)
            for name in ("route_guard.py", "tunnel_service.py"):
                shutil.copy2(SOURCE / name, ROOT / name)
            SYSTEM_APP.rename(ORIGINAL)
            launcher.rename(SYSTEM_APP)
            if MONITOR.exists():
                MONITOR.rename(backup / MONITOR.name)
            monitor.rename(MONITOR)
            run("/usr/bin/codesign", "--verify", "--strict", str(ORIGINAL))
            register(SYSTEM_APP)
            register(MONITOR)
            bootstrap()
            STATE.write_text(json.dumps({"backup": backup.name}) + "\n")
        except BaseException:
            restore(backup)
            raise
        export_monitor()
    start_monitor()
    print("Antigravity 保护入口与代理监控已安装。")


if __name__ == "__main__":
    os.umask(0o077)
    if sys.argv[1:] == ["--update-monitor"]:
        update_monitor()
    elif sys.argv[1:] == ["--update-launcher"]:
        update_launcher()
    elif sys.argv[1:] == ["--update-guard"]:
        update_guard()
    elif sys.argv[1:] == ["--restore"]:
        require_antigravity_closed()
        saved = json.loads(STATE.read_text())
        backup = ROOT / saved["backup"]
        if not backup.is_dir() or backup.parent != ROOT or not backup.name.startswith("Backup-"):
            raise RuntimeError("找不到恢复备份。")
        restore(backup)
        print("已恢复 Antigravity 原来的启动方式。")
    elif not sys.argv[1:]:
        require_antigravity_closed()
        install()
    else:
        raise SystemExit("用法: install.py [--update-monitor | --update-launcher | --update-guard | --restore]")
