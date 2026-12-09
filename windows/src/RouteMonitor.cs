using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Media;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AppProxyGuard
{
    public class ProtectedAppProfile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ExecutablePath { get; set; }
        public string SupportDirectory { get; set; }
        public string CallbackScheme { get; set; }
        public string ExpectedRegion { get; set; }
        public bool IsHyperV { get; set; }

        public string AppDirectory
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ExecutablePath)) return "";
                return ProcessInspector.NormalizePath(Path.GetDirectoryName(ExecutablePath));
            }
        }

        public static List<ProtectedAppProfile> LoadProfiles()
        {
            List<ProtectedAppProfile> profiles = new List<ProtectedAppProfile>();
            string root = AppConstants.SupportRoot;

            // Default primary profile (Antigravity)
            TunnelSettings primarySettings = TunnelSettings.Load(root);
            profiles.Add(FromSettings(root, primarySettings));

            // Hyper-V VM protection card when enabled
            if (primarySettings != null && primarySettings.VmRelayEnabled)
            {
                ProtectedAppProfile hv = new ProtectedAppProfile();
                hv.Id = AppConstants.HyperVAppId;
                string vmLabel = primarySettings.EffectiveVmName;
                hv.Name = string.Equals(vmLabel, "Hyper-V", StringComparison.OrdinalIgnoreCase)
                    ? "Hyper-V"
                    : ("Hyper-V · " + vmLabel);
                hv.SupportDirectory = root;
                hv.ExpectedRegion = !string.IsNullOrWhiteSpace(primarySettings.ExpectedRegionName)
                    ? primarySettings.ExpectedRegionName
                    : "马来西亚";
                hv.IsHyperV = true;
                profiles.Add(hv);
            }

            // Optional multi-app registry: %LOCALAPPDATA%\AntigravityTunnel\apps.json
            string appsPath = Path.Combine(root, "apps.json");
            Dictionary<string, object> appsDoc = JsonHelper.ReadDict(appsPath);
            if (appsDoc != null)
            {
                object rawList;
                if (appsDoc.TryGetValue("apps", out rawList))
                {
                    object[] arr = rawList as object[];
                    if (arr == null && rawList is System.Collections.ArrayList)
                    {
                        arr = ((System.Collections.ArrayList)rawList).ToArray();
                    }
                    if (arr != null)
                    {
                        foreach (object item in arr)
                        {
                            Dictionary<string, object> entry = item as Dictionary<string, object>;
                            if (entry == null) continue;
                            string dir = JsonHelper.GetString(entry, "supportDirectory");
                            if (string.IsNullOrWhiteSpace(dir)) continue;
                            string fullDir = Environment.ExpandEnvironmentVariables(dir);
                            TunnelSettings s = TunnelSettings.Load(fullDir);
                            ProtectedAppProfile p = FromSettings(fullDir, s);
                            string overrideId = JsonHelper.GetString(entry, "id");
                            string overrideName = JsonHelper.GetString(entry, "name");
                            string overrideExe = JsonHelper.GetString(entry, "appPath");
                            if (!string.IsNullOrWhiteSpace(overrideId)) p.Id = overrideId;
                            if (!string.IsNullOrWhiteSpace(overrideName)) p.Name = overrideName;
                            if (!string.IsNullOrWhiteSpace(overrideExe)) p.ExecutablePath = overrideExe;
                            if (!profiles.Any(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                            {
                                profiles.Add(p);
                            }
                        }
                    }
                }
            }

            return profiles;
        }

        private static ProtectedAppProfile FromSettings(string supportDir, TunnelSettings s)
        {
            string defaultExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "antigravity", "Antigravity.exe");

            ProtectedAppProfile p = new ProtectedAppProfile();
            p.Id = (s != null && !string.IsNullOrWhiteSpace(s.appId)) ? s.appId : AppConstants.DefaultAppId;
            p.Name = (s != null && !string.IsNullOrWhiteSpace(s.appName)) ? s.appName : AppConstants.DefaultAppName;
            p.ExecutablePath = (s != null && !string.IsNullOrWhiteSpace(s.appPath)) ? s.appPath : defaultExe;
            p.SupportDirectory = supportDir;
            p.CallbackScheme = (s != null && !string.IsNullOrWhiteSpace(s.callbackScheme)) ? s.callbackScheme : AppConstants.DefaultCallbackScheme;
            p.ExpectedRegion = (s != null && !string.IsNullOrWhiteSpace(s.ExpectedRegionName)) ? s.ExpectedRegionName : "马来西亚";
            return p;
        }
    }

    public class ExitIp
    {
        public string Ip { get; set; }
        public string Country { get; set; }

        public string Location
        {
            get { return RegionNames.FormatLocation(Country); }
        }
    }

    public class SystemRoute
    {
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Selection { get; set; }
        public string ProxyUrl { get; set; }
        public bool UsesPac { get; set; }
        public HashSet<int> Ports { get; set; }

        public SystemRoute()
        {
            Title = "读取中";
            Detail = "";
            Ports = new HashSet<int>();
        }
    }

    public class AppTraffic
    {
        public bool Running { get; set; }
        public bool ProtectedLaunch { get; set; }
        public int TunCount { get; set; }
        public int OutsideCount { get; set; }

        public bool SameAs(AppTraffic other)
        {
            if (other == null) return false;
            return Running == other.Running
                && ProtectedLaunch == other.ProtectedLaunch
                && TunCount == other.TunCount
                && OutsideCount == other.OutsideCount;
        }
    }

    public class GlobalSample
    {
        public SystemRoute System { get; set; }
        public ExitIp Exit { get; set; }
        public DateTime? Time { get; set; }

        public GlobalSample()
        {
            System = new SystemRoute();
        }
    }

    public class Protection
    {
        public string State { get; set; }
        public string Ip { get; set; }
        public string Country { get; set; }
        public string PinnedIp { get; set; }
        public string LastIp { get; set; }
        public bool PinIp { get; set; }

        public Protection(string state)
        {
            State = state ?? "guard_unavailable";
        }

        public bool Ready
        {
            get { return State == "ready"; }
        }

        public string FallbackIp
        {
            get { return !string.IsNullOrEmpty(PinnedIp) ? PinnedIp : LastIp; }
        }

        public ExitIp Exit
        {
            get
            {
                if (string.IsNullOrEmpty(Ip) || string.IsNullOrEmpty(Country)) return null;
                return new ExitIp { Ip = Ip, Country = Country };
            }
        }

        public static Protection Load(string directory)
        {
            GuardStatusRecord record = GuardStatusRecord.Read(directory);
            if (record == null || string.IsNullOrWhiteSpace(record.state))
            {
                return new Protection("guard_unavailable");
            }
            double age = UnixClock.Now() - record.observedAt;
            string fallback = !string.IsNullOrEmpty(record.lastIP) ? record.lastIP : record.ip;
            bool pinFlag = record.pinIP.HasValue ? record.pinIP.Value : !string.IsNullOrEmpty(record.pinnedIP);
            if (age < 0.0 || age >= AppConstants.HealthTtlSeconds)
            {
                Protection stale = new Protection("guard_stale");
                stale.PinnedIp = record.pinnedIP;
                stale.LastIp = fallback;
                stale.PinIp = pinFlag;
                return stale;
            }
            Protection p = new Protection(record.state);
            p.Ip = record.ip;
            p.Country = record.country;
            p.PinnedIp = record.pinnedIP;
            p.LastIp = fallback;
            p.PinIp = pinFlag;
            return p;
        }

        public string Title(string expectedRegion)
        {
            switch (State)
            {
                case "ready": return "保护已就绪";
                case "starting": return "正在检查专用线路";
                case "ip_changed": return "已断网 · 出口 IP 变更";
                case "region_changed":
                    return !string.IsNullOrEmpty(expectedRegion)
                        ? ("已断网 · 出口不是" + expectedRegion)
                        : "已断网 · 出口地区异常";
                case "unreachable": return "已断网 · 专用出口探测失败";
                case "tun_unavailable": return "已断网 · 专用线路不可用";
                case "pin_unavailable": return "已断网 · 固定 IP 配置异常";
                case "guard_stale": return "已断网 · 保护状态未更新";
                default: return "已断网 · 保护服务不可用";
            }
        }

        public string ShortTitle
        {
            get
            {
                switch (State)
                {
                    case "ready": return "保护就绪";
                    case "starting": return "检测中";
                    case "ip_changed": return "IP 变更";
                    case "region_changed": return "地区异常";
                    case "unreachable": return "探测失败";
                    case "tun_unavailable": return "线路不可用";
                    case "pin_unavailable": return "配置异常";
                    case "guard_stale": return "状态未更新";
                    default: return "服务不可用";
                }
            }
        }

        public bool SameAs(Protection other)
        {
            if (other == null) return false;
            return string.Equals(State, other.State, StringComparison.Ordinal)
                && string.Equals(Ip, other.Ip, StringComparison.Ordinal)
                && string.Equals(Country, other.Country, StringComparison.Ordinal)
                && string.Equals(PinnedIp, other.PinnedIp, StringComparison.Ordinal)
                && string.Equals(LastIp, other.LastIp, StringComparison.Ordinal)
                && PinIp == other.PinIp;
        }
    }

    public class ProtectedAppState
    {
        public ProtectedAppProfile Profile { get; private set; }
        public TunnelSettings Settings { get; set; }
        public Protection Protection { get; set; }
        public AppTraffic Traffic { get; set; }
        public bool Opening { get; set; }
        public string Message { get; set; }

        public string Id { get { return Profile.Id; } }

        public ProtectedAppState(ProtectedAppProfile profile, TunnelSettings settings)
        {
            Profile = profile;
            Settings = settings;
            Protection = new Protection("starting");
            Traffic = new AppTraffic();
        }

        public MonitorCondition Condition
        {
            get
            {
                if (Traffic.Running && (!Traffic.ProtectedLaunch || Traffic.OutsideCount > 0))
                {
                    if (Profile.IsHyperV)
                    {
                        return MonitorCondition.Warning("虚拟机未接入隔离交换机", Id + ":unprotected_launch");
                    }
                    return Traffic.ProtectedLaunch
                        ? MonitorCondition.Warning("发现专用代理外的连接", Id + ":outside")
                        : MonitorCondition.Warning("未受保护的启动", Id + ":unprotected_launch");
                }
                if (Protection.Ready) return MonitorCondition.Ready();
                if (Protection.State == "starting") return MonitorCondition.Checking();
                string region = (Settings != null && !string.IsNullOrEmpty(Settings.ExpectedRegionName))
                    ? Settings.ExpectedRegionName
                    : Profile.ExpectedRegion;
                return MonitorCondition.Warning(
                    Protection.Title(region),
                    Id + ":" + Protection.State + ":" + (Protection.Ip ?? ""));
            }
        }

        public string StatusBadge
        {
            get
            {
                if (Traffic.Running && !Traffic.ProtectedLaunch) return Profile.IsHyperV ? "未隔离" : "未受保护";
                if (Traffic.Running && Traffic.OutsideCount > 0) return "异常连接";
                return Protection.ShortTitle;
            }
        }

        public bool CanOpen
        {
            get { return Settings != null && Protection.Ready && !Opening; }
        }

        public bool IsTransientStartupWarning
        {
            get
            {
                return (Protection.State == "guard_unavailable" || Protection.State == "guard_stale")
                    && !Traffic.Running;
            }
        }
    }

    internal static class RouteProbeHelper
    {
        private const string TraceUrl = "https://www.cloudflare.com/cdn-cgi/trace";

        public static GlobalSample SampleGlobal()
        {
            SystemRoute sys = DetectSystemRoute();
            ExitIp exit = ProbeGlobalTrace(sys.ProxyUrl, sys.UsesPac);
            GlobalSample sample = new GlobalSample();
            sample.System = sys;
            sample.Exit = exit;
            sample.Time = DateTime.Now;
            return sample;
        }

        private static SystemRoute DetectSystemRoute()
        {
            string proxyServer = null;
            string autoConfig = null;
            bool proxyEnabled = false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key != null)
                    {
                        object en = key.GetValue("ProxyEnable");
                        proxyEnabled = (en is int) && ((int)en) != 0;
                        proxyServer = key.GetValue("ProxyServer") as string;
                        autoConfig = key.GetValue("AutoConfigURL") as string;
                    }
                }
            }
            catch
            {
            }

            string endpoint = null;
            string proxyUrl = null;
            HashSet<int> ports = new HashSet<int>();
            HashSet<string> proxyHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (proxyEnabled && !string.IsNullOrWhiteSpace(proxyServer))
            {
                ParseProxyServer(proxyServer, out endpoint, out proxyUrl, ports, proxyHosts);
            }

            bool usesPac = !string.IsNullOrWhiteSpace(autoConfig);
            NetworkRouteInfo bestRoute = WindowsNetwork.GetBestInterfaceFor("104.16.124.96");
            bool isTun = bestRoute != null && bestRoute.IsTun;
            string ifaceName = bestRoute != null ? bestRoute.Name : "";

            List<string> routeParts = new List<string>();
            if (isTun && !string.IsNullOrEmpty(ifaceName)) routeParts.Add("TUN " + ifaceName);
            if (usesPac) routeParts.Add("系统 PAC");
            else if (!string.IsNullOrEmpty(endpoint)) routeParts.Add(endpoint);
            string routeText = string.Join("  ·  ", routeParts.ToArray());

            // Check Clash Verge / Clash Party controller API
            ClashControllerClient.ClashInfo clash = ClashControllerClient.Discover();
            if (clash != null && clash.Configs != null)
            {
                HashSet<int> corePorts = new HashSet<int>();
                foreach (string k in new[] { "mixed-port", "port", "socks-port" })
                {
                    int p = JsonHelper.GetInt(clash.Configs, k, 0);
                    if (p > 0) corePorts.Add(p);
                }
                HashSet<int> sysPorts = new HashSet<int>(ports);
                foreach (int cp in corePorts) ports.Add(cp);

                Dictionary<string, object> tunCfg = JsonHelper.GetDict(clash.Configs, "tun");
                string tunDevice = JsonHelper.GetString(tunCfg, "device");
                bool tunEnabled = JsonHelper.GetNullableBool(tunCfg, "enable") ?? false;

                bool hasLocalProxyHost = proxyHosts.Contains("127.0.0.1") || proxyHosts.Contains("localhost") || proxyHosts.Contains("::1");
                bool byProxy = hasLocalProxyHost && sysPorts.Any(p => corePorts.Contains(p));
                bool byTun = isTun && tunEnabled
                    && (string.IsNullOrEmpty(tunDevice) || string.Equals(tunDevice, ifaceName, StringComparison.OrdinalIgnoreCase));

                if (byProxy || byTun)
                {
                    string mode = (JsonHelper.GetString(clash.Configs, "mode") ?? "").ToLowerInvariant();
                    string modeLabel = null;
                    if (mode == "rule") modeLabel = "规则模式";
                    else if (mode == "global") modeLabel = "全局模式";
                    else if (mode == "direct") modeLabel = "直连模式";

                    string selection = ResolveClashSelection(clash, mode);
                    List<string> details = new List<string>();
                    if (!string.IsNullOrEmpty(modeLabel)) details.Add(modeLabel);
                    if (!string.IsNullOrEmpty(routeText)) details.Add(routeText);

                    SystemRoute r = new SystemRoute();
                    r.Title = clash.ClientTitle;
                    r.Detail = string.Join("  ·  ", details.ToArray());
                    r.Selection = selection;
                    r.ProxyUrl = proxyUrl;
                    r.UsesPac = usesPac;
                    r.Ports = ports;
                    return r;
                }
            }

            SystemRoute fallback = new SystemRoute();
            if (!string.IsNullOrEmpty(endpoint) || usesPac) fallback.Title = "系统代理";
            else if (isTun) fallback.Title = "系统 TUN";
            else fallback.Title = "直连";
            fallback.Detail = !string.IsNullOrEmpty(routeText) ? routeText : ifaceName;
            fallback.ProxyUrl = proxyUrl;
            fallback.UsesPac = usesPac;
            fallback.Ports = ports;
            return fallback;
        }

        private static string ResolveClashSelection(ClashControllerClient.ClashInfo clash, string mode)
        {
            try
            {
                if (mode == "direct") return "DIRECT";
                string key = null;
                if (mode == "global")
                {
                    key = "GLOBAL";
                }
                else
                {
                    Dictionary<string, object> rulesDoc = ClashControllerClient.Query(clash, "/rules");
                    object rawRules;
                    if (rulesDoc != null && rulesDoc.TryGetValue("rules", out rawRules))
                    {
                        object[] arr = rawRules as object[];
                        if (arr == null && rawRules is System.Collections.ArrayList)
                            arr = ((System.Collections.ArrayList)rawRules).ToArray();
                        if (arr != null)
                        {
                            for (int i = arr.Length - 1; i >= 0; i--)
                            {
                                Dictionary<string, object> rule = arr[i] as Dictionary<string, object>;
                                if (rule == null) continue;
                                if (string.Equals(JsonHelper.GetString(rule, "type"), "match", StringComparison.OrdinalIgnoreCase))
                                {
                                    key = JsonHelper.GetString(rule, "proxy");
                                    break;
                                }
                            }
                        }
                    }
                }

                Dictionary<string, object> proxiesDoc = ClashControllerClient.Query(clash, "/proxies");
                Dictionary<string, object> proxies = JsonHelper.GetDict(proxiesDoc, "proxies");
                if (proxies == null) return key;

                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                string selected = null;
                while (!string.IsNullOrEmpty(key) && seen.Add(key))
                {
                    selected = key;
                    Dictionary<string, object> node = JsonHelper.GetDict(proxies, key);
                    string next = JsonHelper.GetString(node, "now");
                    if (string.IsNullOrEmpty(next)) break;
                    key = next;
                }
                return selected;
            }
            catch
            {
                return null;
            }
        }

        private static void ParseProxyServer(string raw, out string primaryEndpoint, out string primaryProxyUrl,
            HashSet<int> ports, HashSet<string> hosts)
        {
            primaryEndpoint = null;
            primaryProxyUrl = null;
            string httpsEp = null;
            string httpEp = null;
            string socksEp = null;

            string[] parts = raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string item = part.Trim();
                int eq = item.IndexOf('=');
                string scheme = null;
                string value = item;
                if (eq > 0)
                {
                    scheme = item.Substring(0, eq).Trim().ToLowerInvariant();
                    value = item.Substring(eq + 1).Trim();
                }

                value = StripScheme(value);
                string host;
                int port;
                if (!SplitHostPort(value, out host, out port)) continue;
                ports.Add(port);
                hosts.Add(host);

                string formatted = (host.Contains(":") ? ("[" + host + "]") : host) + ":" + port.ToString(CultureInfo.InvariantCulture);
                if (scheme == null)
                {
                    if (httpsEp == null) httpsEp = formatted;
                    if (httpEp == null) httpEp = formatted;
                }
                else if (scheme == "https") httpsEp = formatted;
                else if (scheme == "http") httpEp = formatted;
                else if (scheme == "socks" || scheme == "socks5") socksEp = formatted;
            }

            if (httpsEp != null)
            {
                primaryEndpoint = httpsEp;
                primaryProxyUrl = "http://" + httpsEp;
            }
            else if (httpEp != null)
            {
                primaryEndpoint = httpEp;
                primaryProxyUrl = "http://" + httpEp;
            }
            else if (socksEp != null)
            {
                primaryEndpoint = socksEp;
                primaryProxyUrl = "socks5h://" + socksEp;
            }
        }

        private static string StripScheme(string value)
        {
            int idx = value.IndexOf("://", StringComparison.Ordinal);
            return idx >= 0 ? value.Substring(idx + 3) : value;
        }

        private static bool SplitHostPort(string value, out string host, out int port)
        {
            host = null;
            port = 0;
            if (string.IsNullOrWhiteSpace(value)) return false;
            int lastColon = value.LastIndexOf(':');
            if (lastColon <= 0 || lastColon >= value.Length - 1) return false;
            string portPart = value.Substring(lastColon + 1).Trim();
            if (!int.TryParse(portPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port <= 0 || port > 65535)
                return false;
            host = value.Substring(0, lastColon).Trim().Trim('[', ']');
            return !string.IsNullOrEmpty(host);
        }

        private static ExitIp ProbeGlobalTrace(string proxyUrl, bool usePac)
        {
            string text = null;
            if (usePac)
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    using (HttpClientHandler handler = new HttpClientHandler())
                    {
                        handler.UseProxy = true;
                        handler.Proxy = WebRequest.DefaultWebProxy;
                        using (HttpClient client = new HttpClient(handler))
                        {
                            client.Timeout = TimeSpan.FromSeconds(8);
                            HttpResponseMessage resp = client.GetAsync(TraceUrl).GetAwaiter().GetResult();
                            if (resp.IsSuccessStatusCode)
                            {
                                text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                            }
                        }
                    }
                }
                catch
                {
                }
            }
            else
            {
                try
                {
                    List<string> args = new List<string>
                    {
                        "-q", "--silent", "--fail",
                        "--connect-timeout", "4",
                        "--max-time", "8",
                        "--noproxy", string.IsNullOrEmpty(proxyUrl) ? "*" : ""
                    };
                    if (!string.IsNullOrEmpty(proxyUrl))
                    {
                        args.Add("--proxy");
                        args.Add(proxyUrl);
                    }
                    args.Add(TraceUrl);

                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = CurlHelper.CurlExecutable;
                    psi.Arguments = CurlHelper.JoinArgs(args);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    CurlHelper.ClearProxyEnv(psi);

                    using (Process proc = Process.Start(psi))
                    {
                        if (proc != null)
                        {
                            string stdout = proc.StandardOutput.ReadToEnd();
                            if (proc.WaitForExit(10000) && proc.ExitCode == 0)
                            {
                                text = stdout;
                            }
                            else if (!proc.HasExited)
                            {
                                try { proc.Kill(); } catch { }
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            if (string.IsNullOrEmpty(text)) return null;
            string ip = null;
            string country = null;
            foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq);
                string v = line.Substring(eq + 1);
                if (k == "ip") ip = v.Trim();
                else if (k == "loc") country = v.Trim();
            }
            if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(country) || country.Length != 2) return null;
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed)) return null;
            return new ExitIp { Ip = ip, Country = country.ToUpperInvariant() };
        }

        public static AppTraffic SampleAppTraffic(ProtectedAppProfile profile, TunnelSettings settings,
            SystemRoute system, List<ProcessRecord> processes, List<TcpConnEntry> tcpConnections)
        {
            AppTraffic result = new AppTraffic();
            if (profile.IsHyperV)
            {
                return SampleHyperVTraffic(settings, processes, tcpConnections);
            }
            List<ProcessRecord> roots = ProcessInspector.FindRootAppProcesses(processes, profile.ExecutablePath);
            if (roots.Count == 0) return result;

            result.Running = true;
            if (settings != null)
            {
                string expectedArg = settings.Argument;
                result.ProtectedLaunch = roots.All(r =>
                    r.CommandLine != null && r.CommandLine.IndexOf(expectedArg, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            string appDirPrefix = profile.AppDirectory + "\\";
            HashSet<int> appPids = new HashSet<int>();
            foreach (ProcessRecord p in processes)
            {
                string norm = ProcessInspector.NormalizePath(p.ExecutablePath);
                if (!string.IsNullOrEmpty(norm) && norm.StartsWith(appDirPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    appPids.Add(p.Pid);
                }
            }

            int relayPort = settings != null ? settings.EffectiveRelayPort : -1;
            HashSet<int> viaLocalPorts = new HashSet<int>();
            HashSet<string> outsideConns = new HashSet<string>(StringComparer.Ordinal);

            foreach (TcpConnEntry conn in tcpConnections)
            {
                if (conn.State != WindowsTcpTable.MIB_TCP_STATE_ESTAB) continue;
                if (!appPids.Contains(conn.Pid)) continue;

                bool isRelay = relayPort > 0
                    && IPAddress.IsLoopback(conn.RemoteAddress)
                    && conn.RemotePort == relayPort;

                if (isRelay)
                {
                    viaLocalPorts.Add(conn.LocalPort);
                }
                else
                {
                    bool remoteLocal = IpValidator.IsLocalAddress(conn.RemoteAddress);
                    bool hitsSystemProxy = IPAddress.IsLoopback(conn.RemoteAddress)
                        && system != null
                        && system.Ports.Contains(conn.RemotePort);
                    if (!remoteLocal || hitsSystemProxy)
                    {
                        outsideConns.Add(conn.LocalPort.ToString(CultureInfo.InvariantCulture) + "->"
                            + conn.RemoteAddress.ToString() + ":" + conn.RemotePort.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }

            result.TunCount = viaLocalPorts.Count;
            result.OutsideCount = outsideConns.Count;
            return result;
        }

        private static AppTraffic SampleHyperVTraffic(TunnelSettings settings,
            List<ProcessRecord> processes, List<TcpConnEntry> tcpConnections)
        {
            AppTraffic result = new AppTraffic();
            bool vmRunning = processes.Any(p => string.Equals(p.Name, "vmwp.exe", StringComparison.OrdinalIgnoreCase));
            if (!vmRunning) return result;

            result.Running = true;
            if (settings == null || !settings.VmRelayEnabled)
            {
                result.ProtectedLaunch = false;
                return result;
            }

            string vmHost = settings.EffectiveVmRelayHost;
            int vmPort = settings.EffectiveVmRelayPort;
            bool switchReady = WindowsNetwork.HasLocalIpv4Address(vmHost);

            IPAddress bindIp;
            int activeConns = 0;
            if (switchReady && IPAddress.TryParse(vmHost, out bindIp))
            {
                foreach (TcpConnEntry conn in tcpConnections)
                {
                    if (conn.State != WindowsTcpTable.MIB_TCP_STATE_ESTAB) continue;
                    if (conn.LocalPort == vmPort && bindIp.Equals(conn.LocalAddress))
                    {
                        activeConns++;
                    }
                }
            }

            result.TunCount = activeConns;
            if (!switchReady)
            {
                result.ProtectedLaunch = false;
                return result;
            }

            bool hasIsolatedNeighbor = activeConns > 0
                || WindowsNetwork.HasActiveDynamicArpNeighbor(settings.EffectiveVmSwitchName);
            if (hasIsolatedNeighbor)
            {
                result.ProtectedLaunch = true;
                return result;
            }

            bool hasDefaultSwitchNeighbor = WindowsNetwork.HasActiveDynamicArpNeighbor("Default Switch");
            result.ProtectedLaunch = !hasDefaultSwitchNeighbor;
            return result;
        }
    }

    internal static class WindowActivator
    {
        private const int SW_RESTORE = 9;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        public static bool ActivateAnyWindow(HashSet<int> pids)
        {
            IntPtr target = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pids.Contains((int)pid))
                {
                    target = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (target == IntPtr.Zero) return false;
            if (IsIconic(target)) ShowWindow(target, SW_RESTORE);
            SetForegroundWindow(target);
            return true;
        }
    }

    public class MonitorModel
    {
        private readonly Dispatcher _dispatcher;
        private readonly Stopwatch _uptime = Stopwatch.StartNew();
        private DispatcherTimer _timer;
        private MonitorCondition _lastCondition = MonitorCondition.Checking();
        private string _lastWarning;
        private bool _watching;

        public GlobalSample Global { get; private set; }
        public List<ProtectedAppState> Apps { get; private set; }
        public bool Reading { get; private set; }

        public Action OnStateChanged;
        public Action<MonitorCondition> OnConditionChange;
        public Action OnWarning;
        public Action OnLaunchFailure;

        public MonitorModel(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            Global = new GlobalSample();
            Apps = ProtectedAppProfile.LoadProfiles()
                .Select(p => new ProtectedAppState(p, TunnelSettings.Load(p.SupportDirectory)))
                .ToList();
        }

        public void Start()
        {
            Refresh();
            Tick();
            _timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += delegate { Tick(); };
            _timer.Start();
        }

        public void Stop()
        {
            if (_timer != null) _timer.Stop();
        }

        public int ReadyCount
        {
            get { return Apps.Count(a => a.Condition.Kind == ConditionKind.Ready); }
        }

        public List<ProtectedAppState> WarningApps
        {
            get { return Apps.Where(a => a.Condition.WarningKey != null).ToList(); }
        }

        public MonitorCondition Condition
        {
            get
            {
                if (Apps.Count == 0) return MonitorCondition.Ready();
                List<ProtectedAppState> warnings = WarningApps;
                if (warnings.Count > 0)
                {
                    if (warnings.Count == 1)
                    {
                        ProtectedAppState first = warnings[0];
                        if (Apps.Count > 1)
                        {
                            return MonitorCondition.Warning(
                                first.Profile.Name + " · " + first.Condition.Title,
                                first.Condition.WarningKey ?? first.Id);
                        }
                        return first.Condition;
                    }
                    string combined = string.Join("|", warnings.Select(w => w.Condition.WarningKey ?? w.Id).OrderBy(k => k, StringComparer.Ordinal).ToArray());
                    return MonitorCondition.Warning(warnings.Count.ToString(CultureInfo.InvariantCulture) + " 个应用保护异常", combined);
                }
                if (Apps.Any(a => a.Condition.Kind == ConditionKind.Checking))
                {
                    return MonitorCondition.Checking();
                }
                return MonitorCondition.Ready();
            }
        }

        public string HeaderSummary
        {
            get
            {
                if (Apps.Count == 0) return "暂未配置受保护应用";
                MonitorCondition cond = Condition;
                switch (cond.Kind)
                {
                    case ConditionKind.Ready:
                        return Apps.Count == 1 ? "保护已就绪" : ("全部 " + Apps.Count.ToString(CultureInfo.InvariantCulture) + " 项保护已就绪");
                    case ConditionKind.Checking:
                        return "正在检查专用线路";
                    default:
                        return cond.Title;
                }
            }
        }

        public void Refresh()
        {
            bool changed = UpdateProtections();
            WarnIfNeeded();
            if (Reading)
            {
                if (changed) NotifyStateChanged();
                return;
            }
            Reading = true;
            NotifyStateChanged();

            Task.Run(delegate
            {
                GlobalSample sample;
                try
                {
                    sample = RouteProbeHelper.SampleGlobal();
                }
                catch (Exception ex)
                {
                    SafeLogger.Write("route-monitor", "global_sample_error=" + ex.GetType().Name);
                    sample = new GlobalSample();
                    sample.Time = DateTime.Now;
                }
                _dispatcher.BeginInvoke(new Action(delegate
                {
                    Global = sample;
                    Reading = false;
                    NotifyStateChanged();
                }));
            });
        }

        private void Tick()
        {
            bool changed = UpdateProtections();
            if (!Global.Time.HasValue || (DateTime.Now - Global.Time.Value).TotalSeconds >= 20.0)
            {
                Refresh();
            }
            WarnIfNeeded();
            if (changed) NotifyStateChanged();

            if (_watching) return;
            _watching = true;

            List<ProtectedAppState> snapshot = Apps.ToList();
            SystemRoute sysSnapshot = Global.System;

            Task.Run(delegate
            {
                List<KeyValuePair<string, AppTraffic>> results = new List<KeyValuePair<string, AppTraffic>>();
                try
                {
                    List<ProcessRecord> procs = ProcessInspector.ListProcesses();
                    List<TcpConnEntry> tcps = WindowsTcpTable.GetAllTcpConnections();
                    foreach (ProtectedAppState app in snapshot)
                    {
                        AppTraffic traffic = RouteProbeHelper.SampleAppTraffic(app.Profile, app.Settings, sysSnapshot, procs, tcps);
                        results.Add(new KeyValuePair<string, AppTraffic>(app.Id, traffic));
                    }
                }
                catch (Exception ex)
                {
                    SafeLogger.Write("route-monitor", "traffic_sample_error=" + ex.GetType().Name);
                }
                _dispatcher.BeginInvoke(new Action(delegate
                {
                    bool anyChange = false;
                    foreach (KeyValuePair<string, AppTraffic> item in results)
                    {
                        ProtectedAppState target = Apps.FirstOrDefault(a => a.Id == item.Key);
                        if (target != null && !target.Traffic.SameAs(item.Value))
                        {
                            target.Traffic = item.Value;
                            anyChange = true;
                        }
                    }
                    _watching = false;
                    WarnIfNeeded();
                    if (anyChange) NotifyStateChanged();
                }));
            });
        }

        private bool UpdateProtections()
        {
            bool changed = false;
            foreach (ProtectedAppState app in Apps)
            {
                // Reload settings if not yet loaded
                if (app.Settings == null)
                {
                    app.Settings = TunnelSettings.Load(app.Profile.SupportDirectory);
                }
                Protection next = Protection.Load(app.Profile.SupportDirectory);
                if (!next.SameAs(app.Protection))
                {
                    string prevState = app.Protection.State;
                    if (!string.Equals(next.State, prevState, StringComparison.Ordinal))
                    {
                        SafeLogger.Write("route-monitor",
                            "Dedicated check [" + app.Profile.Name + "]: " + prevState + " -> " + next.State);
                        if (next.Ready && app.Message == "正在复核新出口…")
                        {
                            app.Message = null;
                        }
                    }
                    app.Protection = next;
                    changed = true;
                }
            }
            return changed;
        }

        private void WarnIfNeeded()
        {
            MonitorCondition cond = Condition;
            if (!cond.Equals(_lastCondition))
            {
                _lastCondition = cond;
                if (OnConditionChange != null) OnConditionChange(cond);
            }

            List<ProtectedAppState> warnings = WarningApps;
            if (warnings.Count > 0
                && warnings.All(w => w.IsTransientStartupWarning)
                && _uptime.Elapsed.TotalSeconds < 15.0)
            {
                return;
            }

            string warning = cond.WarningKey;
            if (!string.Equals(warning, _lastWarning, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(warning)
                    && (warning.IndexOf(":outside", StringComparison.Ordinal) >= 0
                        || warning.IndexOf(":unprotected_launch", StringComparison.Ordinal) >= 0))
                {
                    SafeLogger.Write("route-monitor", "App connection check: " + warning);
                }
                if (!string.IsNullOrEmpty(warning) && OnWarning != null)
                {
                    OnWarning();
                }
            }
            _lastWarning = warning;
        }

        public void Launch(string appId, string[] forwardArgs)
        {
            ProtectedAppState app = Apps.FirstOrDefault(a => string.IsNullOrEmpty(appId) || a.Id == appId);
            if (app == null || app.Opening) return;

            UpdateProtections();
            app.Message = null;

            if (app.Settings == null || !app.Protection.Ready)
            {
                app.Message = "专用线路恢复后再启动 " + app.Profile.Name + "。";
                NotifyStateChanged();
                WarnIfNeeded();
                if (OnLaunchFailure != null) OnLaunchFailure();
                return;
            }

            if (app.Profile.IsHyperV)
            {
                try
                {
                    ProcessStartInfo hvPsi = new ProcessStartInfo();
                    hvPsi.FileName = "mmc.exe";
                    hvPsi.Arguments = "virtmgmt.msc";
                    hvPsi.UseShellExecute = true;
                    Process.Start(hvPsi);
                }
                catch
                {
                    app.Message = "无法打开 Hyper-V 管理器。";
                    NotifyStateChanged();
                }
                return;
            }

            if (!File.Exists(app.Profile.ExecutablePath))
            {
                app.Message = "未找到 " + app.Profile.Name + " 可执行文件。";
                NotifyStateChanged();
                if (OnLaunchFailure != null) OnLaunchFailure();
                return;
            }

            List<ProcessRecord> procs = ProcessInspector.ListProcesses();
            List<ProcessRecord> roots = ProcessInspector.FindRootAppProcesses(procs, app.Profile.ExecutablePath);
            if (roots.Count > 0)
            {
                bool allProtected = roots.All(r =>
                    r.CommandLine != null && r.CommandLine.IndexOf(app.Settings.Argument, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!allProtected)
                {
                    app.Message = "检测到未受保护的 " + app.Profile.Name + "，可点击「保护重启」接入专用代理。";
                    NotifyStateChanged();
                    if (OnLaunchFailure != null) OnLaunchFailure();
                    return;
                }
                if (forwardArgs == null || forwardArgs.Length == 0)
                {
                    HashSet<int> pids = new HashSet<int>(roots.Select(r => r.Pid));
                    WindowActivator.ActivateAnyWindow(pids);
                    return;
                }
            }

            app.Opening = true;
            NotifyStateChanged();

            List<string> args = new List<string>
            {
                app.Settings.Argument,
                "--proxy-bypass-list=<-loopback>;localhost;127.0.0.1;[::1]",
                "--disable-quic",
                "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"
            };
            if (forwardArgs != null)
            {
                foreach (string a in forwardArgs)
                {
                    if (!string.IsNullOrWhiteSpace(a)) args.Add(a);
                }
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = app.Profile.ExecutablePath;
                psi.Arguments = CurlHelper.JoinArgs(args);
                psi.WorkingDirectory = Path.GetDirectoryName(app.Profile.ExecutablePath);
                psi.UseShellExecute = false;

                string endpoint = app.Settings.ProxyUrl;
                string bypass = "localhost,127.0.0.1,::1";
                psi.EnvironmentVariables["HTTP_PROXY"] = endpoint;
                psi.EnvironmentVariables["HTTPS_PROXY"] = endpoint;
                psi.EnvironmentVariables["ALL_PROXY"] = endpoint;
                psi.EnvironmentVariables["http_proxy"] = endpoint;
                psi.EnvironmentVariables["https_proxy"] = endpoint;
                psi.EnvironmentVariables["all_proxy"] = endpoint;
                psi.EnvironmentVariables["NO_PROXY"] = bypass;
                psi.EnvironmentVariables["no_proxy"] = bypass;
                psi.EnvironmentVariables["NODE_USE_ENV_PROXY"] = "1";

                Process.Start(psi);
                app.Opening = false;
                app.Message = null;
            }
            catch (Exception ex)
            {
                app.Opening = false;
                app.Message = app.Profile.Name + " 启动失败：" + ex.Message;
                if (OnLaunchFailure != null) OnLaunchFailure();
            }

            NotifyStateChanged();
            Tick();
        }

        public void RestartProtected(string appId)
        {
            ProtectedAppState app = Apps.FirstOrDefault(a => a.Id == appId);
            if (app == null || app.Opening) return;

            UpdateProtections();
            app.Message = null;
            if (app.Settings == null || !app.Protection.Ready)
            {
                app.Message = "专用线路恢复后再重启 " + app.Profile.Name + "。";
                NotifyStateChanged();
                WarnIfNeeded();
                if (OnLaunchFailure != null) OnLaunchFailure();
                return;
            }

            List<ProcessRecord> procs = ProcessInspector.ListProcesses();
            List<ProcessRecord> roots = ProcessInspector.FindRootAppProcesses(procs, app.Profile.ExecutablePath);
            if (roots.Count == 0)
            {
                Launch(appId, null);
                return;
            }

            app.Opening = true;
            app.Message = "正在安全退出 " + app.Profile.Name + " 并以保护代理重启…";
            NotifyStateChanged();

            foreach (ProcessRecord root in roots)
            {
                try
                {
                    using (Process p = Process.GetProcessById(root.Pid))
                    {
                        p.CloseMainWindow();
                    }
                }
                catch
                {
                }
            }

            string targetId = app.Id;
            string exePath = app.Profile.ExecutablePath;
            string appDirPrefix = app.Profile.AppDirectory + "\\";

            Task.Run(async delegate
            {
                bool terminated = false;
                for (int i = 0; i < 40; i++)
                {
                    await Task.Delay(200);
                    List<ProcessRecord> current = ProcessInspector.ListProcesses();
                    bool anyAlive = current.Any(p =>
                    {
                        string norm = ProcessInspector.NormalizePath(p.ExecutablePath);
                        return !string.IsNullOrEmpty(norm)
                            && norm.StartsWith(appDirPrefix, StringComparison.OrdinalIgnoreCase);
                    });
                    if (!anyAlive)
                    {
                        terminated = true;
                        break;
                    }
                }

                await _dispatcher.InvokeAsync(delegate
                {
                    ProtectedAppState target = Apps.FirstOrDefault(a => a.Id == targetId);
                    if (target == null) return;
                    target.Opening = false;
                    if (terminated)
                    {
                        Task.Delay(250).ContinueWith(delegate
                        {
                            _dispatcher.BeginInvoke(new Action(delegate { Launch(targetId, null); }));
                        });
                    }
                    else
                    {
                        target.Message = "未能自动退出 " + target.Profile.Name + "，请先手动关闭后重试。";
                        NotifyStateChanged();
                        if (OnLaunchFailure != null) OnLaunchFailure();
                        Tick();
                    }
                });
            });
        }

        public void AcceptChange(string appId, string ip, string pinned)
        {
            ProtectedAppState app = Apps.FirstOrDefault(a => a.Id == appId);
            if (app == null) return;

            Protection current = Protection.Load(app.Profile.SupportDirectory);
            if (current.State != "ip_changed" || current.Ip != ip || current.PinnedIp != pinned)
            {
                app.Message = "出口又发生了变化，请重新确认。";
                NotifyStateChanged();
                Tick();
                return;
            }

            try
            {
                Dictionary<string, object> payload = new Dictionary<string, object>();
                payload["ip"] = ip;
                payload["pinnedIP"] = pinned;
                JsonHelper.WriteAtomic(Path.Combine(app.Profile.SupportDirectory, "accept-ip.json"), payload);
                app.Message = "正在复核新出口…";
            }
            catch
            {
                app.Message = "未能保存确认，仍保持断网。";
            }
            NotifyStateChanged();
        }

        private void NotifyStateChanged()
        {
            if (OnStateChanged != null) OnStateChanged();
        }
    }

    internal static class DpiHelper
    {
        private const int MDT_EFFECTIVE_DPI = 0;
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public static void EnablePerMonitorDpi()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)) return;
            }
            catch
            {
            }
            try { SetProcessDPIAware(); } catch { }
        }

        public static double GetScaleForScreen(Forms.Screen screen)
        {
            try
            {
                POINT pt = new POINT
                {
                    X = screen.Bounds.Left + screen.Bounds.Width / 2,
                    Y = screen.Bounds.Top + screen.Bounds.Height / 2
                };
                IntPtr mon = MonitorFromPoint(pt, 2);
                uint dx, dy;
                if (mon != IntPtr.Zero && GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out dx, out dy) == 0 && dx > 0)
                {
                    return dx / 96.0;
                }
            }
            catch
            {
            }
            return 1.0;
        }

        public static bool IsAnyMouseButtonPressed()
        {
            const int VK_LBUTTON = 0x01;
            const int VK_RBUTTON = 0x02;
            const int VK_MBUTTON = 0x04;
            return (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
                || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0
                || (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;
        }
    }

    internal class EdgeShelfController
    {
        private enum EntryMode { Hover, Manual, Warning }

        private class DisplayInfo
        {
            public Rectangle Bounds;
            public Rectangle WorkingArea;
            public double Scale;
            public Rectangle TabPhys;
            public Rectangle TriggerPhys;
            public EdgeTabWindow TabWindow;

            public DisplayInfo(Forms.Screen screen)
            {
                Bounds = screen.Bounds;
                WorkingArea = screen.WorkingArea;
                Scale = DpiHelper.GetScaleForScreen(screen);

                int tabW = (int)Math.Round(EdgeTabWindow.TabWidth * Scale);
                int tabH = (int)Math.Round(EdgeTabWindow.TabHeight * Scale);
                int tabX = WorkingArea.Right - tabW;
                int tabY = WorkingArea.Top + (int)Math.Round(WorkingArea.Height * 0.30) - tabH / 2;

                TabPhys = new Rectangle(tabX, tabY, tabW, tabH);
                int padX = (int)Math.Round(6 * Scale);
                int padY = (int)Math.Round(8 * Scale);
                TriggerPhys = Rectangle.Intersect(
                    Rectangle.Inflate(TabPhys, padX, padY),
                    Bounds);
            }

            public Rectangle PanelCardPhys(double panelLogicalHeight)
            {
                double cardLogicalH = Math.Max(120.0, panelLogicalHeight - RouteShelfWindow.ShadowPadTop - RouteShelfWindow.ShadowPadBottom);
                int cardW = (int)Math.Round(RouteShelfWindow.PanelWidth * Scale);
                int cardH = Math.Min((int)Math.Round(cardLogicalH * Scale), Math.Max(120, WorkingArea.Height - (int)Math.Round(16 * Scale)));
                int gap = (int)Math.Round(5 * Scale);
                int margin = (int)Math.Round(8 * Scale);

                int cardX = TabPhys.Left - cardW - gap;
                int cardTop = TabPhys.Top - (int)Math.Round(4 * Scale);
                if (cardTop + cardH > WorkingArea.Bottom - margin)
                {
                    cardTop = WorkingArea.Bottom - margin - cardH;
                }
                if (cardTop < WorkingArea.Top + margin)
                {
                    cardTop = WorkingArea.Top + margin;
                }
                return new Rectangle(cardX, cardTop, cardW, cardH);
            }
        }

        private readonly MonitorModel _model;
        private readonly RouteShelfWindow _panel;
        private readonly List<DisplayInfo> _displays = new List<DisplayInfo>();
        private readonly DispatcherTimer _tickTimer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private MonitorCondition _condition = MonitorCondition.Checking();
        private double _panelLogicalHeight = 360.0;
        private int? _activeDisplay;
        private int? _candidateDisplay;
        private double _candidateSince;
        private double? _awaySince;
        private double? _arrivalDeadline;
        private bool _suppressed;
        private int _motionId;

        public EdgeShelfController(MonitorModel model)
        {
            _model = model;
            _panel = new RouteShelfWindow(model);
            _panel.OnEscapePressed = delegate { Hide(true); };
            _panel.OnContentHeightChanged = delegate(double h)
            {
                if (Math.Abs(h - _panelLogicalHeight) > 0.5)
                {
                    _panelLogicalHeight = h;
                    if (_activeDisplay.HasValue)
                    {
                        PositionPanel(_activeDisplay.Value);
                    }
                }
            };

            _tickTimer = new DispatcherTimer();
            _tickTimer.Interval = TimeSpan.FromMilliseconds(33);
            _tickTimer.Tick += delegate { Tick(); };
        }

        public void Start()
        {
            UpdateScreens();
            _tickTimer.Start();
        }

        public void Stop()
        {
            _tickTimer.Stop();
            Hide(false);
            foreach (DisplayInfo d in _displays)
            {
                try { d.TabWindow.Close(); } catch { }
            }
            _displays.Clear();
            try { _panel.Close(); } catch { }
        }

        public void RefreshPanel()
        {
            _panel.Render();
            if (_activeDisplay.HasValue)
            {
                _panelLogicalHeight = _panel.LogicalPanelHeight;
                PositionPanel(_activeDisplay.Value);
            }
        }

        public void UpdateCondition(MonitorCondition condition)
        {
            _condition = condition;
            UpdateTabVisuals();
            _panel.Render();
        }

        public void UpdateScreens()
        {
            Hide(false);
            foreach (DisplayInfo d in _displays)
            {
                try { d.TabWindow.Close(); } catch { }
            }
            _displays.Clear();

            Forms.Screen[] screens = Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                DisplayInfo info = new DisplayInfo(screens[i]);
                EdgeTabWindow tab = new EdgeTabWindow();
                tab.Left = info.TabPhys.Left / info.Scale;
                tab.Top = info.TabPhys.Top / info.Scale;
                tab.UpdateVisual(_condition, false);
                tab.Show();
                info.TabWindow = tab;
                _displays.Add(info);
            }
        }

        public void ShowManually()
        {
            int? idx = CurrentDisplayIndex();
            if (idx.HasValue) Present(idx.Value, EntryMode.Manual);
        }

        public void ShowWarning()
        {
            int? idx = _activeDisplay.HasValue ? _activeDisplay : CurrentDisplayIndex();
            if (idx.HasValue) Present(idx.Value, EntryMode.Warning);
        }

        private int? CurrentDisplayIndex()
        {
            if (_displays.Count == 0) return null;
            DpiHelper.POINT pt;
            if (DpiHelper.GetCursorPos(out pt))
            {
                for (int i = 0; i < _displays.Count; i++)
                {
                    if (_displays[i].Bounds.Contains(pt.X, pt.Y)) return i;
                }
            }
            return 0;
        }

        private void UpdateTabVisuals()
        {
            for (int i = 0; i < _displays.Count; i++)
            {
                bool expanded = _activeDisplay.HasValue && _activeDisplay.Value == i;
                _displays[i].TabWindow.UpdateVisual(_condition, expanded);
            }
        }

        private void Tick()
        {
            if (_displays.Count == 0) return;
            DpiHelper.POINT pt;
            if (!DpiHelper.GetCursorPos(out pt)) return;

            double now = _clock.Elapsed.TotalSeconds;
            int? hot = null;
            for (int i = 0; i < _displays.Count; i++)
            {
                if (_displays[i].TriggerPhys.Contains(pt.X, pt.Y))
                {
                    hot = i;
                    break;
                }
            }
            if (!hot.HasValue) _suppressed = false;

            if (_activeDisplay.HasValue)
            {
                int idx = _activeDisplay.Value;
                if (idx >= _displays.Count)
                {
                    Hide(false);
                    return;
                }
                DisplayInfo disp = _displays[idx];
                Rectangle cardRect = disp.PanelCardPhys(_panelLogicalHeight);
                int pad = (int)Math.Round(6 * disp.Scale);
                Rectangle bodyRect = Rectangle.Inflate(cardRect, pad, pad);

                if (bodyRect.Contains(pt.X, pt.Y) || disp.TriggerPhys.Contains(pt.X, pt.Y))
                {
                    _arrivalDeadline = null;
                    _awaySince = null;
                }
                else if (_arrivalDeadline.HasValue && now < _arrivalDeadline.Value)
                {
                    return;
                }
                else if (_awaySince.HasValue && (now - _awaySince.Value) >= 0.38)
                {
                    Hide(true);
                }
                else if (!_awaySince.HasValue)
                {
                    _awaySince = now;
                }
                return;
            }

            if (!hot.HasValue || _suppressed || DpiHelper.IsAnyMouseButtonPressed())
            {
                _candidateDisplay = null;
                return;
            }

            if (_candidateDisplay.HasValue && _candidateDisplay.Value == hot.Value)
            {
                if ((now - _candidateSince) >= 0.15)
                {
                    Present(hot.Value, EntryMode.Hover);
                }
            }
            else
            {
                _candidateDisplay = hot.Value;
                _candidateSince = now;
            }
        }

        private void Present(int index, EntryMode entry)
        {
            if (index < 0 || index >= _displays.Count) return;
            if (_activeDisplay.HasValue && _activeDisplay.Value == index)
            {
                if (entry == EntryMode.Manual)
                {
                    _arrivalDeadline = _clock.Elapsed.TotalSeconds + 4.0;
                    _panel.Activate();
                }
                return;
            }

            bool wasVisible = _activeDisplay.HasValue;
            _activeDisplay = index;
            _candidateDisplay = null;
            _awaySince = null;
            double now = _clock.Elapsed.TotalSeconds;
            if (entry == EntryMode.Hover) _arrivalDeadline = null;
            else if (entry == EntryMode.Manual) _arrivalDeadline = now + 4.0;
            else _arrivalDeadline = now + 6.0;

            _motionId++;
            UpdateTabVisuals();
            _panel.Render();
            _panelLogicalHeight = _panel.LogicalPanelHeight;
            PositionPanel(index);

            _panel.IsHitTestVisible = true;
            if (!wasVisible)
            {
                _panel.Show();
                _panel.AnimateShow();
            }
            else
            {
                _panel.Opacity = 1.0;
                _panel.Show();
            }

            if (entry == EntryMode.Manual)
            {
                _panel.Activate();
            }
        }

        private void PositionPanel(int displayIndex)
        {
            if (displayIndex < 0 || displayIndex >= _displays.Count) return;
            DisplayInfo disp = _displays[displayIndex];
            Rectangle card = disp.PanelCardPhys(_panelLogicalHeight);
            _panel.Left = (card.Left / disp.Scale) - RouteShelfWindow.ShadowPadLeft;
            _panel.Top = (card.Top / disp.Scale) - RouteShelfWindow.ShadowPadTop;
        }

        private void Hide(bool animated)
        {
            _candidateDisplay = null;
            _awaySince = null;
            _arrivalDeadline = null;
            _activeDisplay = null;
            _panel.ClearProposal();
            UpdateTabVisuals();

            DpiHelper.POINT pt;
            if (DpiHelper.GetCursorPos(out pt))
            {
                _suppressed = _displays.Any(d => d.TriggerPhys.Contains(pt.X, pt.Y));
            }

            _motionId++;
            int dismissal = _motionId;
            _panel.IsHitTestVisible = false;

            if (!_panel.IsVisible || !animated)
            {
                _panel.Hide();
                return;
            }

            _panel.AnimateHide(delegate
            {
                if (_motionId == dismissal)
                {
                    _panel.Hide();
                }
            });
        }
    }

    internal static class LoginLaunchHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string PrefsFileName = "monitor-prefs.json";

        private static string InstalledMonitorExe
        {
            get { return Path.Combine(AppConstants.BinDirectory, "RouteMonitor.exe"); }
        }

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    string val = key.GetValue(AppConstants.StartupRegistryValueName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Register()
        {
            string exe = File.Exists(InstalledMonitorExe) ? InstalledMonitorExe : Process.GetCurrentProcess().MainModule.FileName;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key != null)
                {
                    key.SetValue(AppConstants.StartupRegistryValueName, "\"" + exe + "\"", RegistryValueKind.String);
                }
            }
            MarkDefaultSet(true);
        }

        public static void Unregister()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key != null && key.GetValue(AppConstants.StartupRegistryValueName) != null)
                    {
                        key.DeleteValue(AppConstants.StartupRegistryValueName, false);
                    }
                }
            }
            catch
            {
            }
            MarkDefaultSet(false);
        }

        public static void Toggle()
        {
            if (IsEnabled()) Unregister();
            else Register();
            MarkDefaultSet(true);
        }

        public static void EnableByDefault()
        {
            try
            {
                string currentExe = ProcessInspector.NormalizePath(Process.GetCurrentProcess().MainModule.FileName);
                string installedExe = ProcessInspector.NormalizePath(InstalledMonitorExe);
                if (!string.Equals(currentExe, installedExe, StringComparison.OrdinalIgnoreCase)) return;

                string prefsPath = Path.Combine(AppConstants.SupportRoot, PrefsFileName);
                Dictionary<string, object> prefs = JsonHelper.ReadDict(prefsPath);
                if (prefs != null && (JsonHelper.GetNullableBool(prefs, "didSetDefaultLoginItem") ?? false))
                {
                    return;
                }
                if (!IsEnabled())
                {
                    Register();
                }
                else
                {
                    MarkDefaultSet(true);
                }
            }
            catch
            {
            }
        }

        private static void MarkDefaultSet(bool value)
        {
            try
            {
                string prefsPath = Path.Combine(AppConstants.SupportRoot, PrefsFileName);
                Dictionary<string, object> prefs = JsonHelper.ReadDict(prefsPath) ?? new Dictionary<string, object>();
                prefs["didSetDefaultLoginItem"] = value;
                JsonHelper.WriteAtomic(prefsPath, prefs);
            }
            catch
            {
            }
        }
    }

    internal static class TrayIconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreateShieldIcon(ConditionKind kind)
        {
            bool darkTaskbar = true;
            try
            {
                object val = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", 0);
                if (val is int) darkTaskbar = ((int)val) == 0;
            }
            catch
            {
            }

            Color color;
            switch (kind)
            {
                case ConditionKind.Ready:
                    color = darkTaskbar ? Color.FromArgb(87, 222, 174) : Color.FromArgb(10, 117, 87);
                    break;
                case ConditionKind.Warning:
                    color = darkTaskbar ? Color.FromArgb(255, 173, 97) : Color.FromArgb(184, 84, 10);
                    break;
                default:
                    color = darkTaskbar ? Color.FromArgb(210, 216, 224) : Color.FromArgb(72, 80, 90);
                    break;
            }

            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddPolygon(new[]
                    {
                        new PointF(16f, 3f),
                        new PointF(26.5f, 7.2f),
                        new PointF(26.5f, 15.8f),
                        new PointF(22.5f, 23.6f),
                        new PointF(16f, 28.5f),
                        new PointF(9.5f, 23.6f),
                        new PointF(5.5f, 15.8f),
                        new PointF(5.5f, 7.2f)
                    });
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(46, color)))
                    {
                        g.FillPath(fill, path);
                    }
                    using (Pen pen = new Pen(color, 2.6f))
                    {
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPath(pen, path);
                    }
                }

                if (kind == ConditionKind.Ready)
                {
                    using (Pen p = new Pen(color, 2.8f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        p.LineJoin = LineJoin.Round;
                        g.DrawLines(p, new[] { new PointF(11.2f, 16.0f), new PointF(14.7f, 19.6f), new PointF(21.2f, 12.6f) });
                    }
                }
                else if (kind == ConditionKind.Warning)
                {
                    using (Pen p = new Pen(color, 2.8f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        g.DrawLine(p, 16f, 10.2f, 16f, 17.5f);
                    }
                    using (SolidBrush b = new SolidBrush(color))
                    {
                        g.FillEllipse(b, 14.3f, 20.0f, 3.4f, 3.4f);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }

    internal class MonitorHost
    {
        private const string StopEventName = "Local\\AppProxyGuard.RouteMonitor.Stop";

        private readonly Application _wpfApp;
        private readonly MonitorModel _model;
        private readonly EdgeShelfController _shelf;
        private Forms.NotifyIcon _tray;
        private Forms.ToolStripMenuItem _loginItem;
        private Icon _currentTrayIcon;
        private CancellationTokenSource _ipcCts;
        private EventWaitHandle _stopEvent;

        public MonitorHost(Application wpfApp)
        {
            _wpfApp = wpfApp;
            _model = new MonitorModel(wpfApp.Dispatcher);
            _shelf = new EdgeShelfController(_model);
        }

        public void Start(string initialLaunchAppId, string[] initialLaunchArgs, bool showPanelNow)
        {
            EnsureGuardRunning();
            SetupTray();
            StartIpcServer();
            StartStopListener();

            _model.OnStateChanged = delegate { _shelf.RefreshPanel(); };
            _model.OnConditionChange = delegate(MonitorCondition c) { SetCondition(c); };
            _model.OnLaunchFailure = delegate { _shelf.ShowWarning(); };
            _model.OnWarning = delegate
            {
                _shelf.ShowWarning();
                try { SystemSounds.Exclamation.Play(); } catch { }
            };

            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.UserPreferenceChanged += OnThemeChanged;

            _shelf.Start();
            _model.Start();
            LoginLaunchHelper.EnableByDefault();

            if (!string.IsNullOrEmpty(initialLaunchAppId) || (initialLaunchArgs != null && initialLaunchArgs.Length > 0))
            {
                _model.Launch(initialLaunchAppId, initialLaunchArgs);
            }
            else if (showPanelNow)
            {
                _shelf.ShowManually();
            }
        }

        public void Shutdown()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.UserPreferenceChanged -= OnThemeChanged;

            if (_ipcCts != null)
            {
                try { _ipcCts.Cancel(); } catch { }
            }
            if (_stopEvent != null)
            {
                try { _stopEvent.Dispose(); } catch { }
            }
            _model.Stop();
            _shelf.Stop();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            if (_currentTrayIcon != null)
            {
                _currentTrayIcon.Dispose();
                _currentTrayIcon = null;
            }
            _wpfApp.Shutdown();
        }

        private void EnsureGuardRunning()
        {
            try
            {
                Mutex existing;
                if (Mutex.TryOpenExisting(AppConstants.GuardMutexName, out existing))
                {
                    existing.Dispose();
                    return;
                }
                string guardExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TunnelGuard.exe");
                if (!File.Exists(guardExe))
                {
                    guardExe = Path.Combine(AppConstants.BinDirectory, "TunnelGuard.exe");
                }
                if (!File.Exists(guardExe)) return;

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = guardExe;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch
            {
            }
        }

        private void SetupTray()
        {
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            Forms.ToolStripMenuItem showItem = new Forms.ToolStripMenuItem("显示代理监控");
            showItem.Click += delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(delegate { _shelf.ShowManually(); })); };
            menu.Items.Add(showItem);

            _loginItem = new Forms.ToolStripMenuItem("开机自启");
            _loginItem.Click += delegate
            {
                try
                {
                    LoginLaunchHelper.Toggle();
                }
                catch (Exception ex)
                {
                    Forms.MessageBox.Show(ex.Message, "无法更改开机自启", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Warning);
                }
            };
            menu.Items.Add(_loginItem);

            Forms.ToolStripMenuItem logItem = new Forms.ToolStripMenuItem("打开日志目录");
            logItem.Click += delegate
            {
                try
                {
                    Directory.CreateDirectory(AppConstants.LogsDirectory);
                    Process.Start("explorer.exe", AppConstants.LogsDirectory);
                }
                catch
                {
                }
            };
            menu.Items.Add(logItem);

            menu.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem quitItem = new Forms.ToolStripMenuItem("退出代理监控");
            quitItem.Click += delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(Shutdown)); };
            menu.Items.Add(quitItem);

            menu.Opening += delegate
            {
                _loginItem.Checked = LoginLaunchHelper.IsEnabled();
            };

            _tray = new Forms.NotifyIcon();
            _tray.ContextMenuStrip = menu;
            _tray.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_model.Condition.WarningKey == null) _shelf.ShowManually();
                        else _shelf.ShowWarning();
                    }));
                }
            };
            SetCondition(MonitorCondition.Checking());
            _tray.Visible = true;
        }

        private void SetCondition(MonitorCondition condition)
        {
            _shelf.UpdateCondition(condition);
            if (_tray != null)
            {
                string tip = "代理监控 · " + condition.Title;
                if (tip.Length > 63) tip = tip.Substring(0, 62) + "…";
                _tray.Text = tip;

                Icon nextIcon = TrayIconFactory.CreateShieldIcon(condition.Kind);
                Icon prev = _currentTrayIcon;
                _currentTrayIcon = nextIcon;
                _tray.Icon = nextIcon;
                if (prev != null) prev.Dispose();
            }
        }

        private void OnDisplayChanged(object sender, EventArgs e)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate { _shelf.UpdateScreens(); }));
        }

        private void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate { SetCondition(_model.Condition); }));
        }

        private void StartStopListener()
        {
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName);
            _stopEvent.Reset();
            ThreadPool.RegisterWaitForSingleObject(
                _stopEvent,
                delegate { _wpfApp.Dispatcher.BeginInvoke(new Action(Shutdown)); },
                null,
                -1,
                true);
        }

        private void StartIpcServer()
        {
            _ipcCts = new CancellationTokenSource();
            CancellationToken token = _ipcCts.Token;
            Task.Run(delegate
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(
                            AppConstants.MonitorPipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            IAsyncResult ar = server.BeginWaitForConnection(null, null);
                            WaitHandle.WaitAny(new[] { ar.AsyncWaitHandle, token.WaitHandle });
                            if (token.IsCancellationRequested) break;
                            server.EndWaitForConnection(ar);

                            using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string line = reader.ReadLine();
                                HandleIpcLine(line);
                            }
                        }
                    }
                    catch
                    {
                        if (token.IsCancellationRequested) break;
                        Thread.Sleep(200);
                    }
                }
            });
        }

        private void HandleIpcLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            Dictionary<string, object> msg = JsonHelper.ParseDict(line);
            if (msg == null) return;
            string action = JsonHelper.GetString(msg, "action");

            _wpfApp.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (action == "show")
                {
                    if (_model.Condition.WarningKey == null) _shelf.ShowManually();
                    else _shelf.ShowWarning();
                }
                else if (action == "launch")
                {
                    string appId = JsonHelper.GetString(msg, "app");
                    List<string> args = new List<string>();
                    object rawArgs;
                    if (msg.TryGetValue("args", out rawArgs))
                    {
                        object[] arr = rawArgs as object[];
                        if (arr == null && rawArgs is System.Collections.ArrayList)
                            arr = ((System.Collections.ArrayList)rawArgs).ToArray();
                        if (arr != null)
                        {
                            foreach (object a in arr)
                            {
                                if (a != null) args.Add(Convert.ToString(a, CultureInfo.InvariantCulture));
                            }
                        }
                    }
                    _model.Launch(appId, args.ToArray());
                }
            }));
        }
    }

    internal static class RouteMonitorProgram
    {
        private const string StopEventName = "Local\\AppProxyGuard.RouteMonitor.Stop";

        [STAThread]
        private static int Main(string[] args)
        {
            CurlHelper.SanitizeProcessEnvironment();
            DpiHelper.EnablePerMonitorDpi();

            string first = (args != null && args.Length > 0) ? args[0] : null;
            if (string.Equals(first, "--login-status", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(LoginLaunchHelper.IsEnabled() ? "enabled" : "disabled");
                return 0;
            }
            if (string.Equals(first, "--register-login", StringComparison.OrdinalIgnoreCase))
            {
                LoginLaunchHelper.Register();
                return 0;
            }
            if (string.Equals(first, "--unregister-login", StringComparison.OrdinalIgnoreCase))
            {
                LoginLaunchHelper.Unregister();
                return 0;
            }
            if (string.Equals(first, "--stop", StringComparison.OrdinalIgnoreCase))
            {
                EventWaitHandle ev;
                if (EventWaitHandle.TryOpenExisting(StopEventName, out ev))
                {
                    using (ev) { ev.Set(); }
                }
                return 0;
            }
            if (string.Equals(first, "--render-preview", StringComparison.OrdinalIgnoreCase) && args.Length >= 2)
            {
                return RenderPreview(args[1]);
            }

            bool isLaunch = string.Equals(first, "--launch", StringComparison.OrdinalIgnoreCase);
            bool showPanelNow = args != null && args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));
            string launchAppId = null;
            string[] launchArgs = null;
            if (isLaunch)
            {
                launchAppId = AppConstants.DefaultAppId;
                List<string> rest = new List<string>();
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--app" && i + 1 < args.Length)
                    {
                        launchAppId = args[++i];
                    }
                    else
                    {
                        rest.Add(args[i]);
                    }
                }
                launchArgs = rest.ToArray();
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, AppConstants.MonitorMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    ForwardToExisting(isLaunch, launchAppId, launchArgs);
                    return 0;
                }

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
                {
                    SafeLogger.Write("route-monitor", "unhandled=" + e.Exception.GetType().Name + ":" + e.Exception.Message);
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    Exception ex = e.ExceptionObject as Exception;
                    if (ex != null)
                    {
                        SafeLogger.Write("route-monitor", "fatal=" + ex.GetType().Name + ":" + ex.Message);
                    }
                };
                MonitorHost host = new MonitorHost(app);
                app.Startup += delegate { host.Start(launchAppId, launchArgs, showPanelNow); };
                app.Run();
                return 0;
            }
        }

        private static int RenderPreview(string outputPath)
        {
            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += delegate
            {
                MonitorModel model = new MonitorModel(app.Dispatcher);
                RouteShelfWindow win = new RouteShelfWindow(model);
                model.OnStateChanged = delegate { win.Render(); };
                model.Start();

                Stopwatch sw = Stopwatch.StartNew();
                DispatcherTimer timer = new DispatcherTimer();
                timer.Interval = TimeSpan.FromMilliseconds(200);
                timer.Tick += delegate
                {
                    if ((model.Reading || !model.Global.Time.HasValue) && sw.Elapsed.TotalSeconds < 12.0)
                    {
                        return;
                    }
                    if (sw.Elapsed.TotalSeconds < 1.5)
                    {
                        return;
                    }
                    timer.Stop();
                    win.Render();
                    UIElement shell = (UIElement)win.Content;
                    shell.Measure(new System.Windows.Size(win.Width, double.PositiveInfinity));
                    System.Windows.Size sz = shell.DesiredSize;
                    shell.Arrange(new Rect(new System.Windows.Point(0, 0), sz));
                    shell.UpdateLayout();

                    double dpi = 192.0;
                    int pxW = Math.Max(1, (int)Math.Ceiling(sz.Width * dpi / 96.0));
                    int pxH = Math.Max(1, (int)Math.Ceiling(sz.Height * dpi / 96.0));
                    RenderTargetBitmap rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, System.Windows.Media.PixelFormats.Pbgra32);
                    System.Windows.Media.DrawingVisual bg = new System.Windows.Media.DrawingVisual();
                    using (System.Windows.Media.DrawingContext dc = bg.RenderOpen())
                    {
                        dc.DrawRectangle(
                            ThemePalette.IsDarkMode()
                                ? ThemePalette.Brush(255, 22, 26, 32)
                                : ThemePalette.Brush(255, 232, 238, 240),
                            null,
                            new Rect(0, 0, sz.Width, sz.Height));
                    }
                    rtb.Render(bg);
                    rtb.Render(shell);

                    string dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    PngBitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(rtb));
                    using (FileStream fs = File.Create(outputPath))
                    {
                        encoder.Save(fs);
                    }
                    model.Stop();
                    app.Shutdown();
                };
                timer.Start();
            };
            app.Run();
            return 0;
        }

        private static void ForwardToExisting(bool isLaunch, string appId, string[] launchArgs)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", AppConstants.MonitorPipeName, PipeDirection.InOut))
                {
                    client.Connect(2000);
                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["action"] = isLaunch ? "launch" : "show";
                    if (isLaunch)
                    {
                        payload["app"] = appId ?? AppConstants.DefaultAppId;
                        payload["args"] = launchArgs ?? new string[0];
                    }
                    string line = JsonHelper.Serialize(payload) + "\n";
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                }
            }
            catch
            {
            }
        }
    }
}
