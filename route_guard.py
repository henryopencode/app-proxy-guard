"""Keep the dedicated relay closed unless the scoped TUN matches its configured policy."""

import asyncio
import contextlib
import ipaddress
import json
import socket
import time
from datetime import datetime
from typing import NamedTuple


TRACE = "https://www.cloudflare.com/cdn-cgi/trace"
FALLBACK_TRACE = "https://one.one.one.one/cdn-cgi/trace"
TRACE_MARKER = "\nROUTE_GUARD_METRICS "
TRACE_METRICS = TRACE_MARKER + "%{http_connect} %{http_code} %{time_connect} %{time_appconnect} %{time_starttransfer}\n"
PROBE_INTERVAL = 5
RETRY_INTERVAL = 1
UNREACHABLE_THRESHOLD = 2
HEALTH_TTL = 25


def read_json(path):
    try:
        return json.loads(path.read_bytes())
    except (OSError, ValueError):
        return None


def write_json(path, value):
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(value) + "\n")
    tmp.replace(path)


def public_ip(value):
    try:
        if not isinstance(value, str):
            return None
        address = ipaddress.ip_address(value)
        return str(address) if address.is_global else None
    except ValueError:
        return None


class ProbeResult(NamedTuple):
    state: str
    ip: str | None = None
    country: str | None = None
    error: str | None = None
    timing: str = ""


def log_event(message):
    stamp = datetime.now().astimezone().isoformat(timespec="milliseconds")
    print(f"{stamp} route-guard {message}", flush=True)


def parse_probe(raw, code, elapsed, expected_country="MY"):
    body, _, metrics = raw.decode("ascii", "ignore").rpartition(TRACE_MARKER)
    try:
        tunnel, http, tcp, tls, first = map(float, metrics.split())
    except ValueError:
        tunnel = http = tcp = tls = first = 0.0
    timing = (f"elapsed={elapsed:.2f}s connect_http={tunnel:.0f} http={http:.0f} "
              f"tcp={tcp:.2f}s tls={tls:.2f}s first_byte={first:.2f}s")
    if code:
        if code == 45:
            return ProbeResult("tun_unavailable", error="interface_bind/curl_45", timing=timing)
        if not tcp:
            phase = "tcp"
        elif tunnel != 200:
            phase = "proxy_connect"
        elif not tls:
            phase = "tls"
        elif http >= 400:
            phase = "http_status"
        elif not first:
            phase = "http_response"
        else:
            phase = "http_body"
        return ProbeResult("unreachable", error=f"{phase}/curl_{code}", timing=timing)

    fields = dict(line.split("=", 1) for line in body.splitlines() if "=" in line)
    ip = public_ip(fields.get("ip"))
    country = fields.get("loc", "")
    if http != 200 or not ip or len(country) != 2 or not country.isalpha() or not country.isupper():
        return ProbeResult("unreachable", error="invalid_response", timing=timing)
    return ProbeResult("ready" if country == expected_country else "region_changed", ip, country, timing=timing)


class Guard:
    def __init__(self, root, settings):
        self.root = root
        self.settings = settings
        self.interface = settings["interface"]
        self.upstream = (settings["gateway"], settings["port"])
        self.pin_ip = bool(settings.get("pinIP", False))
        self.expected_country = str(settings.get("country", "MY")).upper()
        self.pin = root / "pinned-ip.json"
        self.accept = root / "accept-ip.json"
        self.sessions = set()
        self.unreachable_streak = 0
        self.last_ip = None
        self.record = {"state": "starting", "observedAt": 0, "pinIP": self.pin_ip}
        self.last_alert = None
        self.last_probe_report = None

    @property
    def healthy(self):
        age = time.time() - self.record["observedAt"]
        return self.record["state"] == "ready" and 0 <= age < HEALTH_TTL

    def close_sessions(self):
        for session in tuple(self.sessions):
            for connection in tuple(session):
                connection.transport.abort()

    def publish(self, state, ip=None, country=None, pinned=None):
        previous = self.record["state"]
        if state != "ready":
            self.close_sessions()
        if state == "ready" and ip:
            self.last_ip = ip
        self.record = {
            "state": state,
            "ip": ip,
            "country": country,
            "pinnedIP": pinned,
            "lastIP": ip or self.last_ip,
            "pinIP": self.pin_ip,
            "observedAt": time.time(),
        }
        write_json(self.root / "guard-status.json", self.record)
        if state != previous:
            log_event(f"state={previous}->{state}")

    def evaluate(self, observation):
        state, ip, country = observation
        if state == "unreachable":
            self.unreachable_streak += 1
            if (self.record["state"] == "ready"
                    and self.healthy
                    and self.unreachable_streak < UNREACHABLE_THRESHOLD):
                log_event(f"probe_debounce streak={self.unreachable_streak}/{UNREACHABLE_THRESHOLD}")
                return
        else:
            self.unreachable_streak = 0

        if not self.pin_ip:
            self.accept.unlink(missing_ok=True)
            if state != "ready":
                self.publish(state, ip, country, pinned=None)
            else:
                if self.last_ip and ip != self.last_ip:
                    log_event("exit_ip_rotated")
                self.publish("ready", ip, country, pinned=None)
            return

        # Strict single-IP pin mode: a corrupt or mismatched pin needs explicit confirmation.
        saved = read_json(self.pin)
        pinned = (public_ip(saved.get("ip")) if isinstance(saved, dict)
                  and saved.get("node") == self.settings["node"] else None)
        requested = read_json(self.accept)
        self.accept.unlink(missing_ok=True)
        if state != "ready":
            self.publish(state, ip, country, pinned)
        elif self.pin.exists() and not pinned:
            self.publish("pin_unavailable", ip, country)
        elif pinned and ip != pinned and requested != {"ip": ip, "pinnedIP": pinned}:
            self.publish("ip_changed", ip, country, pinned)
        else:
            if ip != pinned:
                write_json(self.pin, {"node": self.settings["node"], "ip": ip})
            self.publish("ready", ip, country, ip)

    async def trace(self, url, timeout):
        started = time.monotonic()
        try:
            proc = await asyncio.create_subprocess_exec(
                "/usr/bin/curl", "-q", "--silent", "--fail",
                "--connect-timeout", f"{min(3, timeout):.3f}", "--max-time", f"{timeout:.3f}",
                "--noproxy", "", "--interface", "if!" + self.interface,
                "--proxy", "http://%s:%d" % self.upstream, "--proto", "=https",
                "--write-out", TRACE_METRICS, url,
                stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.DEVNULL,
            )
            raw, _ = await proc.communicate()
        except OSError as error:
            return ProbeResult("unreachable", error=f"spawn/errno_{error.errno}",
                               timing=f"elapsed={time.monotonic() - started:.2f}s")
        return parse_probe(raw, proc.returncode, time.monotonic() - started,
                           expected_country=self.expected_country)

    async def probe(self):
        result = await self.trace(TRACE, 5)
        attempts = [("primary", result)]
        if result.state == "unreachable":
            # A failed request cannot revalidate the relay or extend its last good sample.
            timeout = 3.0
            if self.record["state"] == "ready":
                timeout = min(timeout, self.record["observedAt"] + HEALTH_TTL - time.time())
            if timeout > 0.05:
                result = await self.trace(FALLBACK_TRACE, timeout)
                attempts.append(("fallback", result))
            else:
                attempts.append(("fallback", ProbeResult("skipped", error="health_window_elapsed")))

        report = tuple((name, attempt.state, attempt.error) for name, attempt in attempts)
        if report != self.last_probe_report:
            normal = (("primary", "ready", None),)
            if report != normal or self.last_probe_report is not None:
                detail = " | ".join(f"{name}={attempt.error or attempt.state} {attempt.timing}".rstrip()
                                    for name, attempt in attempts)
                log_event(f"probe {detail}")
            self.last_probe_report = report
        return result.state, result.ip, result.country

    async def watch(self, child, stopping, route_ready):
        server = await asyncio.start_server(self.client, "127.0.0.1", self.settings["relayPort"])
        missing_routes = 0
        loop = asyncio.get_running_loop()
        try:
            async with server:
                while not stopping() and child.poll() is None:
                    next_probe = loop.time() + PROBE_INTERVAL
                    if route_ready():
                        missing_routes = 0
                        self.evaluate(await self.probe())
                    else:
                        missing_routes += 1
                        self.evaluate(("tun_unavailable", None, None))
                    await self.reopen_monitor_if_needed()
                    if missing_routes >= 3:
                        return
                    if self.unreachable_streak > 0 and self.record["state"] == "ready":
                        until = loop.time() + RETRY_INTERVAL
                    else:
                        until = max(next_probe, loop.time() + 1)
                    while loop.time() < until:
                        if stopping() or child.poll() is not None:
                            return
                        if not self.healthy:
                            self.close_sessions()
                        await asyncio.sleep(min(0.5, max(0, until - loop.time())))
        finally:
            self.publish("tun_unavailable")
            await self.reopen_monitor_if_needed()

    async def reopen_monitor_if_needed(self):
        state = self.record["state"]
        if state == "ready":
            self.last_alert = None
            return
        alert_key = (state, self.record.get("ip"))
        if self.last_alert == alert_key:
            return
        # A monitor window can be closed; an active Antigravity still gets the alert.
        try:
            proc = await asyncio.create_subprocess_exec(
                "/bin/ps", "-axo", "comm=", stdout=asyncio.subprocess.PIPE)
            stdout, _ = await proc.communicate()
            real = self.root / "Original/Antigravity.app/Contents/MacOS/Antigravity"
            if not any(line.strip() == str(real) for line in stdout.decode(errors="replace").splitlines()):
                return
            app = "/Applications/代理监控.app"
            proc = await asyncio.create_subprocess_exec("/usr/bin/open", "-g", "-a", app)
            if await proc.wait() == 0:
                self.last_alert = alert_key
        except OSError:
            pass

    async def client(self, reader, writer):
        if not self.healthy:
            writer.close()
            return
        token = (writer,)
        self.sessions.add(token)
        sock = None
        upstream = None
        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.setblocking(False)
            # Darwin IP_BOUND_IF. Do not let the upstream connection use another route.
            sock.setsockopt(socket.IPPROTO_IP, getattr(socket, "IP_BOUND_IF", 25),
                            socket.if_nametoindex(self.interface))
            await asyncio.wait_for(asyncio.get_running_loop().sock_connect(sock, self.upstream), 3)
            incoming, upstream = await asyncio.open_connection(sock=sock)
            sock = None
            if not self.healthy or writer.is_closing():
                return
            self.sessions.discard(token)
            token = (writer, upstream)
            self.sessions.add(token)
            tasks = [asyncio.create_task(self.pipe(reader, upstream)),
                     asyncio.create_task(self.pipe(incoming, writer))]
            try:
                await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
            finally:
                for task in tasks:
                    task.cancel()
                await asyncio.gather(*tasks, return_exceptions=True)
        except (OSError, TimeoutError):
            pass
        finally:
            self.sessions.discard(token)
            if sock is not None:
                sock.close()
            for connection in (writer, upstream):
                if connection is not None:
                    connection.close()
                    with contextlib.suppress(OSError, TimeoutError):
                        await asyncio.wait_for(connection.wait_closed(), 1)

    async def pipe(self, source, target):
        while self.healthy:
            data = await source.read(65536)
            if not data or not self.healthy:
                break
            target.write(data)
            await target.drain()
