#!/Library/Frameworks/Python.framework/Versions/3.11/bin/python3
"""Run only the private Antigravity gateway; it owns no default route."""
import asyncio
import http.client
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import time

from route_guard import Guard


ROOT = Path.home() / "Library/Application Support/AntigravityTunnel"
CORE = Path("/Applications/Clash Party.app/Contents/Resources/sidecar/mihomo")
STOP = False


def stop(*_):
    global STOP
    STOP = True


class Controller(http.client.HTTPConnection):
    def connect(self):
        self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.sock.settimeout(3)
        self.sock.connect(str(ROOT / "control.sock"))


def api(method, url, body=None):
    conn = Controller("localhost", timeout=3)
    try:
        conn.request(method, url, body, {"Content-Type": "application/json"})
        response = conn.getresponse()
        response.read(8192)
        return response.status
    finally:
        conn.close()


def scoped_route(ip, interface):
    try:
        route = subprocess.run(["/sbin/route", "-n", "get", ip], capture_output=True,
                               text=True, timeout=3)
    except (OSError, subprocess.TimeoutExpired):
        return False
    return any(line.strip() == f"interface: {interface}" for line in route.stdout.splitlines())


def main():
    os.umask(0o077)
    for key in tuple(os.environ):
        if key.lower().endswith("_proxy") or key == "OPENAI_API_KEY":
            os.environ.pop(key)
    for sig in (signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, stop)
    if not CORE.is_file() or not CORE.stat().st_mode & 0o4000:
        raise SystemExit("Clash Party 的 TUN 权限不可用。")
    config = json.loads((ROOT / "monitor.json").read_text())
    guard = Guard(ROOT, config)
    guard.publish("starting")
    control = ROOT / "control.sock"
    control.unlink(missing_ok=True)
    child = subprocess.Popen([str(CORE), "-d", str(ROOT), "-f", str(ROOT / "boot.json")])
    try:
        for _ in range(60):
            if STOP or child.poll() is not None:
                return 1
            if control.exists() and scoped_route(config["gateway"], config["interface"]):
                try:
                    if api("PUT", "/configs?force=true",
                           json.dumps({"path": str(ROOT / "proxy.json")})) == 204:
                        break
                except OSError:
                    pass
            time.sleep(0.2)
        else:
            print("专用 TUN 启动超时。", flush=True)
            return 1
        print("Antigravity scoped TUN ready.", flush=True)
        asyncio.run(guard.watch(child, lambda: STOP,
                                lambda: scoped_route(config["gateway"], config["interface"])))
        return 0 if STOP else 1
    finally:
        if guard.record["state"] == "starting":
            guard.publish("tun_unavailable")
        if child.poll() is None:
            child.terminate()
            try:
                child.wait(timeout=4)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait(timeout=3)
        control.unlink(missing_ok=True)


if __name__ == "__main__":
    raise SystemExit(main())
