using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AppProxyGuard
{
    internal class ProbeResult
    {
        public string State { get; set; }
        public string Ip { get; set; }
        public string Country { get; set; }
        public string Error { get; set; }
        public string Timing { get; set; }

        public ProbeResult(string state, string ip = null, string country = null, string error = null, string timing = "")
        {
            State = state;
            Ip = ip;
            Country = country;
            Error = error;
            Timing = timing ?? "";
        }
    }

    internal class RelaySession
    {
        private readonly object _lock = new object();
        private TcpClient _client;
        private TcpClient _upstream;
        private bool _aborted;

        public RelaySession(TcpClient client)
        {
            _client = client;
        }

        public bool AttachUpstream(TcpClient upstream)
        {
            lock (_lock)
            {
                if (_aborted)
                {
                    AbortClient(upstream);
                    return false;
                }
                _upstream = upstream;
                return true;
            }
        }

        public void Abort()
        {
            TcpClient c;
            TcpClient u;
            lock (_lock)
            {
                _aborted = true;
                c = _client;
                u = _upstream;
                _client = null;
                _upstream = null;
            }
            AbortClient(c);
            AbortClient(u);
        }

        private static void AbortClient(TcpClient tc)
        {
            if (tc == null) return;
            try
            {
                Socket s = tc.Client;
                if (s != null)
                {
                    try { s.LingerState = new LingerOption(true, 0); } catch { }
                    try { s.Close(0); } catch { }
                }
            }
            catch
            {
            }
            try { tc.Close(); } catch { }
        }
    }

    internal class TunnelGuardService
    {
        private const string PrimaryTraceUrl = "https://www.cloudflare.com/cdn-cgi/trace";
        private const string FallbackTraceUrl = "https://one.one.one.one/cdn-cgi/trace";
        private const string TraceMarker = "\nROUTE_GUARD_METRICS ";
        private const string TraceMetricsFormat = "\\nROUTE_GUARD_METRICS %{http_connect} %{http_code} %{time_connect} %{time_appconnect} %{time_starttransfer}\\n";
        private const double ProbeIntervalSeconds = 5.0;
        private const double RetryIntervalSeconds = 1.0;
        private const int UnreachableThreshold = 2;

        private readonly string _root;
        private readonly TunnelSettings _settings;
        private readonly string _pinPath;
        private readonly string _acceptPath;
        private readonly string _statusPath;
        private readonly string _nodeYamlPath;
        private readonly string _runtimeYamlPath;

        private readonly object _sessionsLock = new object();
        private readonly HashSet<RelaySession> _sessions = new HashSet<RelaySession>();

        private readonly object _stateLock = new object();
        private string _state = "starting";
        private string _ip;
        private string _country;
        private string _pinnedIp;
        private string _lastIp;
        private double _observedAt;
        private string _activeInterface;

        private int _unreachableStreak;
        private string _lastAlertKey;
        private string _lastProbeSignature;

        private IntPtr _jobHandle = IntPtr.Zero;
        private Process _mihomoProcess;
        private TcpListener _listener;
        private readonly object _vmListenerLock = new object();
        private TcpListener _vmListener;
        private IPAddress _vmBindAddress;
        private volatile bool _stopping;

        public TunnelGuardService(string root, TunnelSettings settings)
        {
            _root = root;
            _settings = settings;
            _pinPath = Path.Combine(root, "pinned-ip.json");
            _acceptPath = Path.Combine(root, "accept-ip.json");
            _statusPath = Path.Combine(root, "guard-status.json");
            _nodeYamlPath = Path.Combine(root, "node.yaml");
            _runtimeYamlPath = Path.Combine(root, "proxy.runtime.yaml");
        }

        public bool IsHealthy
        {
            get
            {
                lock (_stateLock)
                {
                    double age = UnixClock.Now() - _observedAt;
                    return _state == "ready" && age >= 0.0 && age < AppConstants.HealthTtlSeconds;
                }
            }
        }

        public void RequestStop()
        {
            _stopping = true;
            try
            {
                if (_listener != null) _listener.Stop();
            }
            catch
            {
            }
            StopVmListener();
        }

        public int Run()
        {
            if (string.IsNullOrWhiteSpace(_settings.corePath) || !File.Exists(_settings.corePath))
            {
                SafeLogger.Write("route-guard", "fatal=core_missing");
                Publish("tun_unavailable", null, null, null);
                return 1;
            }
            if (!File.Exists(_nodeYamlPath))
            {
                SafeLogger.Write("route-guard", "fatal=node_config_missing");
                Publish("tun_unavailable", null, null, null);
                return 1;
            }

            _jobHandle = JobObjectHelper.CreateKillOnCloseJob();
            Publish("starting", null, null, null);

            try
            {
                _listener = StartListenerWithRetry(IPAddress.Loopback, _settings.EffectiveRelayPort, 30);
                SafeLogger.Write("route-guard", "relay_listening=127.0.0.1:" + _settings.EffectiveRelayPort.ToString(CultureInfo.InvariantCulture));
                Task.Run(delegate { AcceptLoopAsync(_listener, null); });

                EnsureVmListener();

                WatchLoopAsync().GetAwaiter().GetResult();
                return _stopping ? 0 : 1;
            }
            catch (Exception ex)
            {
                SafeLogger.Write("route-guard", "fatal=" + ex.GetType().Name + ":" + ex.Message);
                return 1;
            }
            finally
            {
                Publish("tun_unavailable", null, null, null);
                if (!_stopping)
                {
                    ReopenMonitorIfNeeded();
                }
                CloseAllSessions();
                try { if (_listener != null) _listener.Stop(); } catch { }
                StopVmListener();
                StopMihomo();
                JobObjectHelper.Close(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }

        private async Task WatchLoopAsync()
        {
            Stopwatch clock = Stopwatch.StartNew();
            double lastRestartAttempt = -999.0;

            while (!_stopping)
            {
                double nextProbe = clock.Elapsed.TotalSeconds + ProbeIntervalSeconds;
                EnsureVmListener();
                NetworkRouteInfo uplink = WindowsNetwork.DetectPhysicalUplink(_settings.@interface);

                if (uplink == null)
                {
                    if (_mihomoProcess != null)
                    {
                        SafeLogger.Write("route-guard", "uplink=none stopping_core");
                        StopMihomo();
                    }
                    _activeInterface = null;
                    Evaluate(new ProbeResult("tun_unavailable", null, null, "no_physical_uplink", ""));
                }
                else
                {
                    bool interfaceChanged = !string.Equals(_activeInterface, uplink.Name, StringComparison.OrdinalIgnoreCase);
                    bool coreDead = _mihomoProcess == null || _mihomoProcess.HasExited;
                    bool portReady = !coreDead && WindowsTcpTable.IsPortOwnedByPid(_settings.EffectivePort, _mihomoProcess.Id);

                    if (interfaceChanged || coreDead || !portReady)
                    {
                        double nowSec = clock.Elapsed.TotalSeconds;
                        if (interfaceChanged || (nowSec - lastRestartAttempt) >= 2.5)
                        {
                            lastRestartAttempt = nowSec;
                            if (interfaceChanged && !string.IsNullOrEmpty(_activeInterface))
                            {
                                SafeLogger.Write("route-guard", "uplink_changed interface=" + uplink.Name);
                            }
                            CloseAllSessions();
                            bool started = StartMihomo(uplink.Name);
                            if (started)
                            {
                                _activeInterface = uplink.Name;
                                portReady = WaitForMihomoPort(8000);
                            }
                            else
                            {
                                _activeInterface = null;
                                portReady = false;
                            }
                        }
                    }

                    if (portReady)
                    {
                        ProbeResult probe = await ProbeAsync();
                        Evaluate(probe);
                    }
                    else
                    {
                        Evaluate(new ProbeResult("tun_unavailable", null, null, "core_not_ready", ""));
                    }
                }

                ReopenMonitorIfNeeded();

                double until;
                lock (_stateLock)
                {
                    if (_unreachableStreak > 0 && _state == "ready")
                    {
                        until = clock.Elapsed.TotalSeconds + RetryIntervalSeconds;
                    }
                    else
                    {
                        until = Math.Max(nextProbe, clock.Elapsed.TotalSeconds + 1.0);
                    }
                }

                while (!_stopping && clock.Elapsed.TotalSeconds < until)
                {
                    if (!IsHealthy)
                    {
                        CloseAllSessions();
                    }
                    if (_mihomoProcess != null && _mihomoProcess.HasExited)
                    {
                        break;
                    }
                    // Fast wake if user confirmed an IP change
                    if (_settings.PinsIP && File.Exists(_acceptPath))
                    {
                        break;
                    }
                    int delayMs = (int)Math.Max(50, Math.Min(500, (until - clock.Elapsed.TotalSeconds) * 1000.0));
                    await Task.Delay(delayMs);
                }
            }
        }

        private bool StartMihomo(string interfaceName)
        {
            StopMihomo();
            try
            {
                string nodeBlock = File.ReadAllText(_nodeYamlPath, Encoding.UTF8);
                StringBuilder yaml = new StringBuilder();
                yaml.AppendLine("# Auto-generated by AppProxyGuard TunnelGuard - do not edit manually");
                yaml.AppendLine("log-level: warning");
                yaml.AppendLine("ipv6: false");
                yaml.AppendLine("allow-lan: false");
                yaml.AppendLine("mode: rule");
                yaml.AppendLine("interface-name: " + YamlQuote(interfaceName));
                yaml.AppendLine("dns:");
                yaml.AppendLine("  enable: true");
                yaml.AppendLine("  ipv6: false");
                yaml.AppendLine("  enhanced-mode: normal");
                yaml.AppendLine("  default-nameserver:");
                yaml.AppendLine("    - 223.5.5.5");
                yaml.AppendLine("    - 119.29.29.29");
                yaml.AppendLine("  proxy-server-nameserver:");
                yaml.AppendLine("    - 223.5.5.5");
                yaml.AppendLine("    - 119.29.29.29");
                yaml.AppendLine("  nameserver:");
                yaml.AppendLine("    - 223.5.5.5");
                yaml.AppendLine("    - 119.29.29.29");
                yaml.AppendLine("listeners:");
                yaml.AppendLine("  - name: dedicated-mixed");
                yaml.AppendLine("    type: mixed");
                yaml.AppendLine("    port: " + _settings.EffectivePort.ToString(CultureInfo.InvariantCulture));
                yaml.AppendLine("    listen: " + _settings.EffectiveGateway);
                yaml.AppendLine("    proxy: " + YamlQuote(_settings.node));
                yaml.AppendLine("proxies:");
                yaml.AppendLine(nodeBlock.TrimEnd());
                yaml.AppendLine("rules:");
                yaml.AppendLine("  - MATCH,REJECT");

                File.WriteAllText(_runtimeYamlPath, yaml.ToString(), new UTF8Encoding(false));

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _settings.corePath;
                psi.Arguments = CurlHelper.JoinArgs(new[] { "-d", _root, "-f", _runtimeYamlPath });
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                CurlHelper.ClearProxyEnv(psi);

                Process child = new Process();
                child.StartInfo = psi;
                child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data) && e.Data.IndexOf("level=error", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        SafeLogger.Write("route-guard", "core_error");
                    }
                };
                child.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        SafeLogger.Write("route-guard", "core_stderr");
                    }
                };

                if (!child.Start()) return false;
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                JobObjectHelper.Assign(_jobHandle, child);
                _mihomoProcess = child;
                SafeLogger.Write("route-guard", "core_started interface=" + interfaceName + " port=" + _settings.EffectivePort.ToString(CultureInfo.InvariantCulture));
                return true;
            }
            catch (Exception ex)
            {
                SafeLogger.Write("route-guard", "core_start_failed=" + ex.GetType().Name);
                return false;
            }
        }

        private bool WaitForMihomoPort(int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!_stopping && sw.ElapsedMilliseconds < timeoutMs)
            {
                if (_mihomoProcess == null || _mihomoProcess.HasExited) return false;
                if (WindowsTcpTable.IsPortOwnedByPid(_settings.EffectivePort, _mihomoProcess.Id))
                {
                    return true;
                }
                Thread.Sleep(150);
            }
            return false;
        }

        private void StopMihomo()
        {
            Process child = _mihomoProcess;
            _mihomoProcess = null;
            if (child == null) return;
            try
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    child.WaitForExit(3000);
                }
            }
            catch
            {
            }
            try { child.Dispose(); } catch { }
        }

        private static string YamlQuote(string value)
        {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private async Task<ProbeResult> ProbeAsync()
        {
            ProbeResult primary = await TraceAsync(PrimaryTraceUrl, 5.0);
            List<KeyValuePair<string, ProbeResult>> attempts = new List<KeyValuePair<string, ProbeResult>>();
            attempts.Add(new KeyValuePair<string, ProbeResult>("primary", primary));
            ProbeResult effective = primary;

            if (primary.State == "unreachable")
            {
                double timeout = 3.0;
                lock (_stateLock)
                {
                    if (_state == "ready")
                    {
                        timeout = Math.Min(timeout, _observedAt + AppConstants.HealthTtlSeconds - UnixClock.Now());
                    }
                }
                if (timeout > 0.05)
                {
                    effective = await TraceAsync(FallbackTraceUrl, timeout);
                    attempts.Add(new KeyValuePair<string, ProbeResult>("fallback", effective));
                }
                else
                {
                    attempts.Add(new KeyValuePair<string, ProbeResult>("fallback", new ProbeResult("skipped", null, null, "health_window_elapsed", "")));
                }
            }

            string signature = string.Join("|", attempts.Select(a => a.Key + ":" + a.Value.State + ":" + (a.Value.Error ?? "")).ToArray());
            if (signature != _lastProbeSignature)
            {
                bool normal = attempts.Count == 1 && attempts[0].Key == "primary" && attempts[0].Value.State == "ready" && attempts[0].Value.Error == null;
                if (!normal || _lastProbeSignature != null)
                {
                    string detail = string.Join(" | ", attempts.Select(a =>
                        (a.Key + "=" + (a.Value.Error ?? a.Value.State) + " " + a.Value.Timing).Trim()).ToArray());
                    SafeLogger.Write("route-guard", "probe " + detail);
                }
                _lastProbeSignature = signature;
            }
            return effective;
        }

        private async Task<ProbeResult> TraceAsync(string url, double timeoutSeconds)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                double connectTimeout = Math.Min(3.0, timeoutSeconds);
                string proxyUrl = string.Format(CultureInfo.InvariantCulture, "http://{0}:{1}", _settings.EffectiveGateway, _settings.EffectivePort);
                string[] args = new[]
                {
                    "-q", "--silent", "--fail",
                    "--connect-timeout", connectTimeout.ToString("F3", CultureInfo.InvariantCulture),
                    "--max-time", timeoutSeconds.ToString("F3", CultureInfo.InvariantCulture),
                    "--noproxy", "",
                    "--proxy", proxyUrl,
                    "--proto", "=https",
                    "--write-out", TraceMetricsFormat,
                    url
                };

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = CurlHelper.CurlExecutable;
                psi.Arguments = CurlHelper.JoinArgs(args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.ASCII;
                CurlHelper.ClearProxyEnv(psi);

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    if (!proc.Start())
                    {
                        return new ProbeResult("unreachable", null, null, "spawn_failed",
                            "elapsed=" + sw.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s");
                    }
                    Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
                    int hardWaitMs = (int)((timeoutSeconds + 3.0) * 1000.0);
                    Task waitTask = Task.Run(delegate { proc.WaitForExit(hardWaitMs); });
                    await waitTask;
                    if (!proc.HasExited)
                    {
                        try { proc.Kill(); } catch { }
                        return new ProbeResult("unreachable", null, null, "timeout_kill",
                            "elapsed=" + sw.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s");
                    }
                    string raw = await stdoutTask;
                    try { await stderrTask; } catch { }
                    return ParseProbe(raw, proc.ExitCode, sw.Elapsed.TotalSeconds, _settings.EffectiveCountry);
                }
            }
            catch (Exception ex)
            {
                return new ProbeResult("unreachable", null, null, "spawn/" + ex.GetType().Name,
                    "elapsed=" + sw.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + "s");
            }
        }

        private static ProbeResult ParseProbe(string raw, int code, double elapsed, string expectedCountry)
        {
            string body = raw ?? "";
            string metrics = "";
            int idx = body.LastIndexOf(TraceMarker, StringComparison.Ordinal);
            if (idx >= 0)
            {
                metrics = body.Substring(idx + TraceMarker.Length);
                body = body.Substring(0, idx);
            }

            double tunnel = 0.0, http = 0.0, tcp = 0.0, tls = 0.0, first = 0.0;
            string[] parts = metrics.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 5)
            {
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out tunnel);
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out http);
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out tcp);
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out tls);
                double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out first);
            }

            string timing = string.Format(
                CultureInfo.InvariantCulture,
                "elapsed={0:F2}s connect_http={1:F0} http={2:F0} tcp={3:F2}s tls={4:F2}s first_byte={5:F2}s",
                elapsed, tunnel, http, tcp, tls, first);

            if (code != 0)
            {
                if (code == 45)
                {
                    return new ProbeResult("tun_unavailable", null, null, "interface_bind/curl_45", timing);
                }
                string phase;
                if (tcp <= 0.0) phase = "tcp";
                else if (Math.Abs(tunnel - 200.0) > 0.1) phase = "proxy_connect";
                else if (tls <= 0.0) phase = "tls";
                else if (http >= 400.0) phase = "http_status";
                else if (first <= 0.0) phase = "http_response";
                else phase = "http_body";
                return new ProbeResult("unreachable", null, null, phase + "/curl_" + code.ToString(CultureInfo.InvariantCulture), timing);
            }

            Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                {
                    fields[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }

            string rawIp;
            fields.TryGetValue("ip", out rawIp);
            string ip = IpValidator.ParsePublicIp(rawIp);

            string country;
            fields.TryGetValue("loc", out country);
            country = country ?? "";

            bool validCountry = country.Length == 2
                && char.IsUpper(country[0]) && char.IsLetter(country[0])
                && char.IsUpper(country[1]) && char.IsLetter(country[1]);

            if (Math.Abs(http - 200.0) > 0.1 || string.IsNullOrEmpty(ip) || !validCountry)
            {
                return new ProbeResult("unreachable", null, null, "invalid_response", timing);
            }

            string state = string.Equals(country, expectedCountry, StringComparison.OrdinalIgnoreCase)
                ? "ready"
                : "region_changed";
            return new ProbeResult(state, ip, country, null, timing);
        }

        private void Evaluate(ProbeResult obs)
        {
            if (obs.State == "unreachable")
            {
                _unreachableStreak++;
                if (_state == "ready" && IsHealthy && _unreachableStreak < UnreachableThreshold)
                {
                    SafeLogger.Write("route-guard", string.Format(
                        CultureInfo.InvariantCulture, "probe_debounce streak={0}/{1}", _unreachableStreak, UnreachableThreshold));
                    return;
                }
            }
            else
            {
                _unreachableStreak = 0;
            }

            if (!_settings.PinsIP)
            {
                TryDelete(_acceptPath);
                if (obs.State != "ready")
                {
                    Publish(obs.State, obs.Ip, obs.Country, null);
                }
                else
                {
                    if (!string.IsNullOrEmpty(_lastIp) && !string.Equals(obs.Ip, _lastIp, StringComparison.Ordinal))
                    {
                        SafeLogger.Write("route-guard", "exit_ip_rotated");
                    }
                    Publish("ready", obs.Ip, obs.Country, null);
                }
                return;
            }

            // Strict single-IP pin mode
            Dictionary<string, object> saved = JsonHelper.ReadDict(_pinPath);
            string pinned = null;
            if (saved != null && string.Equals(JsonHelper.GetString(saved, "node"), _settings.node, StringComparison.Ordinal))
            {
                pinned = IpValidator.ParsePublicIp(JsonHelper.GetString(saved, "ip"));
            }

            Dictionary<string, object> requested = JsonHelper.ReadDict(_acceptPath);
            TryDelete(_acceptPath);

            bool accepted = requested != null
                && string.Equals(JsonHelper.GetString(requested, "ip"), obs.Ip, StringComparison.Ordinal)
                && string.Equals(JsonHelper.GetString(requested, "pinnedIP"), pinned, StringComparison.Ordinal);

            if (obs.State != "ready")
            {
                Publish(obs.State, obs.Ip, obs.Country, pinned);
            }
            else if (File.Exists(_pinPath) && string.IsNullOrEmpty(pinned))
            {
                Publish("pin_unavailable", obs.Ip, obs.Country, null);
            }
            else if (!string.IsNullOrEmpty(pinned) && !string.Equals(obs.Ip, pinned, StringComparison.Ordinal) && !accepted)
            {
                Publish("ip_changed", obs.Ip, obs.Country, pinned);
            }
            else
            {
                if (!string.Equals(obs.Ip, pinned, StringComparison.Ordinal))
                {
                    Dictionary<string, object> pinObj = new Dictionary<string, object>();
                    pinObj["node"] = _settings.node;
                    pinObj["ip"] = obs.Ip;
                    JsonHelper.WriteAtomic(_pinPath, pinObj);
                }
                Publish("ready", obs.Ip, obs.Country, obs.Ip);
            }
        }

        private void Publish(string state, string ip, string country, string pinned)
        {
            string previous;
            Dictionary<string, object> record;
            lock (_stateLock)
            {
                previous = _state;
                if (state != "ready")
                {
                    CloseAllSessions();
                }
                if (state == "ready" && !string.IsNullOrEmpty(ip))
                {
                    _lastIp = ip;
                }
                _state = state;
                _ip = ip;
                _country = country;
                _pinnedIp = pinned;
                _observedAt = UnixClock.Now();

                record = new Dictionary<string, object>();
                record["state"] = state;
                record["ip"] = ip;
                record["country"] = country;
                record["pinnedIP"] = pinned;
                record["lastIP"] = ip ?? _lastIp;
                record["pinIP"] = _settings.PinsIP;
                record["observedAt"] = _observedAt;
                record["interface"] = _activeInterface;
            }

            try
            {
                JsonHelper.WriteAtomic(_statusPath, record);
            }
            catch
            {
            }

            if (!string.Equals(state, previous, StringComparison.Ordinal))
            {
                SafeLogger.Write("route-guard", "state=" + previous + "->" + state);
            }
        }

        private void CloseAllSessions()
        {
            RelaySession[] snapshot;
            lock (_sessionsLock)
            {
                if (_sessions.Count == 0) return;
                snapshot = _sessions.ToArray();
            }
            foreach (RelaySession s in snapshot)
            {
                s.Abort();
            }
        }

        private TcpListener StartListenerWithRetry(IPAddress address, int port, int maxAttempts)
        {
            Exception lastError = null;
            for (int attempt = 1; attempt <= maxAttempts && !_stopping; attempt++)
            {
                TcpListener listener = new TcpListener(address, port);
                try
                {
                    try { listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); } catch { }
                    listener.Start();
                    return listener;
                }
                catch (SocketException ex)
                {
                    lastError = ex;
                    try { listener.Stop(); } catch { }
                    if (attempt == 1)
                    {
                        SafeLogger.Write("route-guard", "relay_bind_retry port=" + port.ToString(CultureInfo.InvariantCulture));
                    }
                    Thread.Sleep(200);
                }
            }
            throw lastError ?? new InvalidOperationException("Failed to bind relay port " + port.ToString(CultureInfo.InvariantCulture));
        }

        private void EnsureVmListener()
        {
            if (!_settings.VmRelayEnabled || _stopping) return;
            string host = _settings.EffectiveVmRelayHost;
            int port = _settings.EffectiveVmRelayPort;
            IPAddress bindIp;
            if (!IPAddress.TryParse(host, out bindIp)) return;

            bool ipAvailable = WindowsNetwork.HasLocalIpv4Address(host);
            lock (_vmListenerLock)
            {
                if (!ipAvailable)
                {
                    if (_vmListener != null)
                    {
                        try { _vmListener.Stop(); } catch { }
                        _vmListener = null;
                        _vmBindAddress = null;
                        SafeLogger.Write("route-guard", "vm_relay_stopped reason=adapter_down");
                    }
                    return;
                }
                if (_vmListener != null) return;

                try
                {
                    TcpListener vmListener = new TcpListener(bindIp, port);
                    try { vmListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); } catch { }
                    vmListener.Start();
                    _vmListener = vmListener;
                    _vmBindAddress = bindIp;
                    SafeLogger.Write("route-guard", "vm_relay_listening=port_" + port.ToString(CultureInfo.InvariantCulture));
                    Task.Run(delegate { AcceptLoopAsync(vmListener, bindIp); });
                }
                catch (Exception ex)
                {
                    SafeLogger.Write("route-guard", "vm_relay_bind_failed=" + ex.GetType().Name);
                }
            }
        }

        private void StopVmListener()
        {
            lock (_vmListenerLock)
            {
                if (_vmListener != null)
                {
                    try { _vmListener.Stop(); } catch { }
                    _vmListener = null;
                    _vmBindAddress = null;
                }
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, IPAddress allowedSubnetAnchor)
        {
            while (!_stopping && listener != null)
            {
                TcpClient client = null;
                bool failed = false;
                try
                {
                    client = await listener.AcceptTcpClientAsync();
                }
                catch
                {
                    if (_stopping) break;
                    if (allowedSubnetAnchor != null)
                    {
                        lock (_vmListenerLock)
                        {
                            if (_vmListener != listener) break;
                        }
                    }
                    failed = true;
                }
                if (failed)
                {
                    await Task.Delay(150);
                    continue;
                }
                if (allowedSubnetAnchor != null)
                {
                    IPEndPoint remote = client.Client != null ? client.Client.RemoteEndPoint as IPEndPoint : null;
                    if (remote == null
                        || (!IPAddress.IsLoopback(remote.Address)
                            && !WindowsNetwork.IsSameSlash24(remote.Address, allowedSubnetAnchor)))
                    {
                        try { client.Close(); } catch { }
                        continue;
                    }
                }
                Task unused = HandleClientAsync(client);
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            if (!IsHealthy)
            {
                try { client.Close(); } catch { }
                return;
            }

            RelaySession session = new RelaySession(client);
            lock (_sessionsLock) { _sessions.Add(session); }
            TcpClient upstream = null;
            try
            {
                client.NoDelay = true;
                upstream = new TcpClient();
                upstream.NoDelay = true;
                Task connectTask = upstream.ConnectAsync(_settings.EffectiveGateway, _settings.EffectivePort);
                Task timeoutTask = Task.Delay(3000);
                Task finished = await Task.WhenAny(connectTask, timeoutTask);
                if (finished != connectTask)
                {
                    return;
                }
                await connectTask;

                if (!IsHealthy || !session.AttachUpstream(upstream))
                {
                    return;
                }

                NetworkStream clientStream = client.GetStream();
                NetworkStream upstreamStream = upstream.GetStream();

                Task t1 = PipeAsync(clientStream, upstreamStream);
                Task t2 = PipeAsync(upstreamStream, clientStream);
                await Task.WhenAny(t1, t2);
            }
            catch
            {
            }
            finally
            {
                lock (_sessionsLock) { _sessions.Remove(session); }
                session.Abort();
                if (upstream != null)
                {
                    try { upstream.Close(); } catch { }
                }
            }
        }

        private async Task PipeAsync(NetworkStream source, NetworkStream target)
        {
            byte[] buffer = new byte[65536];
            while (IsHealthy && !_stopping)
            {
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, 0, buffer.Length);
                }
                catch
                {
                    break;
                }
                if (read <= 0 || !IsHealthy || _stopping) break;
                try
                {
                    await target.WriteAsync(buffer, 0, read);
                }
                catch
                {
                    break;
                }
            }
        }

        private void ReopenMonitorIfNeeded()
        {
            string state;
            string ip;
            lock (_stateLock)
            {
                state = _state;
                ip = _ip;
            }
            if (state == "ready" || state == "starting")
            {
                _lastAlertKey = null;
                return;
            }
            string alertKey = state + "|" + (ip ?? "");
            if (_lastAlertKey == alertKey) return;

            try
            {
                // Auto-open monitor if either protected app or Hyper-V VM is running
                List<ProcessRecord> procs = ProcessInspector.ListProcesses();
                bool appRunning = !string.IsNullOrWhiteSpace(_settings.appPath)
                    && ProcessInspector.FindRootAppProcesses(procs, _settings.appPath).Count > 0;
                bool vmRunning = _settings.VmRelayEnabled
                    && procs.Any(p => string.Equals(p.Name, "vmwp.exe", StringComparison.OrdinalIgnoreCase));
                if (!appRunning && !vmRunning) return;

                // Check if monitor is already running
                Mutex existing;
                if (Mutex.TryOpenExisting(AppConstants.MonitorMutexName, out existing))
                {
                    existing.Dispose();
                    _lastAlertKey = alertKey;
                    return;
                }

                string monitorExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RouteMonitor.exe");
                if (!File.Exists(monitorExe))
                {
                    monitorExe = Path.Combine(AppConstants.BinDirectory, "RouteMonitor.exe");
                }
                if (!File.Exists(monitorExe)) return;

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = monitorExe;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
                _lastAlertKey = alertKey;
            }
            catch
            {
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
    }

    internal static class TunnelGuardProgram
    {
        private const string StopEventName = "Local\\AppProxyGuard.TunnelGuard.Stop";

        [STAThread]
        private static int Main(string[] args)
        {
            CurlHelper.SanitizeProcessEnvironment();
            if (args != null && args.Any(a => string.Equals(a, "--stop", StringComparison.OrdinalIgnoreCase)))
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(StopEventName, out ev))
                {
                    using (ev)
                    {
                        ev.Set();
                    }
                }
                return 0;
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, AppConstants.GuardMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return 0;
                }

                string root = AppConstants.SupportRoot;
                TunnelSettings settings = TunnelSettings.Load(root);
                if (settings == null || string.IsNullOrWhiteSpace(settings.node))
                {
                    SafeLogger.Write("route-guard", "fatal=monitor_json_missing");
                    return 1;
                }

                TunnelGuardService service = new TunnelGuardService(root, settings);
                using (EventWaitHandle stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName))
                {
                    stopEvent.Reset();
                    ThreadPool.RegisterWaitForSingleObject(
                        stopEvent,
                        delegate { service.RequestStop(); },
                        null,
                        -1,
                        true);

                    Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e)
                    {
                        e.Cancel = true;
                        service.RequestStop();
                    };
                    AppDomain.CurrentDomain.ProcessExit += delegate { service.RequestStop(); };

                    return service.Run();
                }
            }
        }
    }
}
