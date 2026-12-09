using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AppProxyGuard
{
    public static class AppConstants
    {
        public const string DefaultAppId = "com.google.antigravity";
        public const string DefaultAppName = "Antigravity";
        public const string DefaultCallbackScheme = "antigravity";
        public const string DefaultCountry = "MY";
        public const int DefaultUpstreamPort = 17925;
        public const int DefaultRelayPort = 17924;
        public const string DefaultVmRelayHost = "172.29.99.1";
        public const int DefaultVmRelayPort = 17926;
        public const string DefaultVmSwitchName = "ProxyGuard Switch";
        public const string HyperVAppId = "microsoft.hyperv";
        public const double HealthTtlSeconds = 25.0;
        public const string StartupRegistryValueName = "AppProxyGuard";
        public const string GuardMutexName = "Local\\AppProxyGuard.TunnelGuard";
        public const string MonitorMutexName = "Local\\AppProxyGuard.RouteMonitor";

        public static string SupportRoot
        {
            get
            {
                string overrideRoot = Environment.GetEnvironmentVariable("APP_PROXY_GUARD_ROOT");
                if (!string.IsNullOrWhiteSpace(overrideRoot))
                {
                    return overrideRoot;
                }
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(localAppData, "AntigravityTunnel");
            }
        }

        public static string BinDirectory
        {
            get { return Path.Combine(SupportRoot, "bin"); }
        }

        public static string LogsDirectory
        {
            get { return Path.Combine(SupportRoot, "logs"); }
        }

        public static string MonitorPipeName
        {
            get
            {
                string sid = "user";
                try
                {
                    WindowsIdentity identity = WindowsIdentity.GetCurrent();
                    if (identity != null && identity.User != null)
                    {
                        sid = identity.User.Value;
                    }
                }
                catch
                {
                }
                return "AppProxyGuard.Monitor." + sid;
            }
        }
    }

    public class TunnelSettings
    {
        public string node { get; set; }
        public string @interface { get; set; }
        public string gateway { get; set; }
        public int port { get; set; }
        public int relayPort { get; set; }
        public bool? pinIP { get; set; }
        public string country { get; set; }
        public string corePath { get; set; }
        public string appId { get; set; }
        public string appName { get; set; }
        public string appPath { get; set; }
        public string callbackScheme { get; set; }
        public string clashConfigPath { get; set; }
        public bool? vmRelayEnabled { get; set; }
        public string vmRelayHost { get; set; }
        public int vmRelayPort { get; set; }
        public string vmSwitchName { get; set; }
        public string vmName { get; set; }

        public bool VmRelayEnabled
        {
            get { return vmRelayEnabled.HasValue && vmRelayEnabled.Value; }
        }

        public string EffectiveVmRelayHost
        {
            get { return string.IsNullOrWhiteSpace(vmRelayHost) ? AppConstants.DefaultVmRelayHost : vmRelayHost.Trim(); }
        }

        public int EffectiveVmRelayPort
        {
            get { return vmRelayPort > 0 ? vmRelayPort : AppConstants.DefaultVmRelayPort; }
        }

        public string EffectiveVmSwitchName
        {
            get { return string.IsNullOrWhiteSpace(vmSwitchName) ? AppConstants.DefaultVmSwitchName : vmSwitchName.Trim(); }
        }

        public string EffectiveVmName
        {
            get { return string.IsNullOrWhiteSpace(vmName) ? "Hyper-V" : vmName.Trim(); }
        }

        public bool PinsIP
        {
            get { return pinIP.HasValue && pinIP.Value; }
        }

        public string EffectiveGateway
        {
            get { return string.IsNullOrWhiteSpace(gateway) ? "127.0.0.1" : gateway.Trim(); }
        }

        public int EffectivePort
        {
            get { return port > 0 ? port : AppConstants.DefaultUpstreamPort; }
        }

        public int EffectiveRelayPort
        {
            get { return relayPort > 0 ? relayPort : AppConstants.DefaultRelayPort; }
        }

        public string EffectiveCountry
        {
            get
            {
                string c = string.IsNullOrWhiteSpace(country) ? AppConstants.DefaultCountry : country.Trim().ToUpperInvariant();
                return c;
            }
        }

        public string ExpectedRegionName
        {
            get { return RegionNames.ChineseName(EffectiveCountry); }
        }

        public string Endpoint
        {
            get { return "127.0.0.1:" + EffectiveRelayPort.ToString(CultureInfo.InvariantCulture); }
        }

        public string ProxyUrl
        {
            get { return "http://" + Endpoint; }
        }

        public string Argument
        {
            get { return "--proxy-server=" + ProxyUrl; }
        }

        public static TunnelSettings Load(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;
            string path = Path.Combine(directory, "monitor.json");
            Dictionary<string, object> dict = JsonHelper.ReadDict(path);
            if (dict == null) return null;

            TunnelSettings s = new TunnelSettings();
            s.node = JsonHelper.GetString(dict, "node");
            s.@interface = JsonHelper.GetString(dict, "interface");
            s.gateway = JsonHelper.GetString(dict, "gateway");
            s.port = JsonHelper.GetInt(dict, "port", AppConstants.DefaultUpstreamPort);
            s.relayPort = JsonHelper.GetInt(dict, "relayPort", AppConstants.DefaultRelayPort);
            s.pinIP = JsonHelper.GetNullableBool(dict, "pinIP");
            s.country = JsonHelper.GetString(dict, "country");
            s.corePath = JsonHelper.GetString(dict, "corePath");
            s.appId = JsonHelper.GetString(dict, "appId");
            s.appName = JsonHelper.GetString(dict, "appName");
            s.appPath = JsonHelper.GetString(dict, "appPath");
            s.callbackScheme = JsonHelper.GetString(dict, "callbackScheme");
            s.clashConfigPath = JsonHelper.GetString(dict, "clashConfigPath");
            s.vmRelayEnabled = JsonHelper.GetNullableBool(dict, "vmRelayEnabled");
            s.vmRelayHost = JsonHelper.GetString(dict, "vmRelayHost");
            s.vmRelayPort = JsonHelper.GetInt(dict, "vmRelayPort", AppConstants.DefaultVmRelayPort);
            s.vmSwitchName = JsonHelper.GetString(dict, "vmSwitchName");
            s.vmName = JsonHelper.GetString(dict, "vmName");
            return s;
        }
    }

    public class GuardStatusRecord
    {
        public string state { get; set; }
        public string ip { get; set; }
        public string country { get; set; }
        public string pinnedIP { get; set; }
        public string lastIP { get; set; }
        public bool? pinIP { get; set; }
        public double observedAt { get; set; }
        public string @interface { get; set; }

        public static GuardStatusRecord Read(string directory)
        {
            string path = Path.Combine(directory, "guard-status.json");
            Dictionary<string, object> dict = JsonHelper.ReadDict(path);
            if (dict == null) return null;

            GuardStatusRecord r = new GuardStatusRecord();
            r.state = JsonHelper.GetString(dict, "state");
            r.ip = JsonHelper.GetString(dict, "ip");
            r.country = JsonHelper.GetString(dict, "country");
            r.pinnedIP = JsonHelper.GetString(dict, "pinnedIP");
            r.lastIP = JsonHelper.GetString(dict, "lastIP");
            r.pinIP = JsonHelper.GetNullableBool(dict, "pinIP");
            r.observedAt = JsonHelper.GetDouble(dict, "observedAt", 0.0);
            r.@interface = JsonHelper.GetString(dict, "interface");
            return r;
        }
    }

    public static class JsonHelper
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 16 * 1024 * 1024;
            return serializer;
        }

        public static Dictionary<string, object> ReadDict(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string text = File.ReadAllText(path, Encoding.UTF8);
                return ParseDict(text);
            }
            catch
            {
                return null;
            }
        }

        public static Dictionary<string, object> ParseDict(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                return CreateSerializer().Deserialize<Dictionary<string, object>>(json);
            }
            catch
            {
                return null;
            }
        }

        public static string Serialize(object value)
        {
            return CreateSerializer().Serialize(value);
        }

        public static void WriteAtomic(string path, object value)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string json = Serialize(value) + "\n";
            string tmp = path + "." + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, null, true);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                File.Copy(tmp, path, true);
                try { File.Delete(tmp); } catch { }
            }
        }

        public static string GetString(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null) return null;
            return Convert.ToString(val, CultureInfo.InvariantCulture);
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static double GetDouble(Dictionary<string, object> dict, string key, double fallback)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static bool? GetNullableBool(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val) || val == null) return null;
            try { return Convert.ToBoolean(val, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict == null || !dict.TryGetValue(key, out val)) return null;
            return val as Dictionary<string, object>;
        }
    }

    public static class UnixClock
    {
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static double Now()
        {
            return (DateTime.UtcNow - Epoch).TotalSeconds;
        }
    }

    public static class SafeLogger
    {
        private static readonly object Sync = new object();

        public static void Write(string component, string message)
        {
            try
            {
                string dir = AppConstants.LogsDirectory;
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, component + ".log");
                string line = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)
                    + " " + component + " " + message;
                lock (Sync)
                {
                    FileInfo info = new FileInfo(file);
                    if (info.Exists && info.Length > 2 * 1024 * 1024)
                    {
                        string backup = file + ".1";
                        try
                        {
                            if (File.Exists(backup)) File.Delete(backup);
                            File.Move(file, backup);
                        }
                        catch
                        {
                        }
                    }
                    File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }
    }

    public static class RegionNames
    {
        private static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "MY", "马来西亚" },
            { "SG", "新加坡" },
            { "HK", "香港" },
            { "TW", "台湾" },
            { "MO", "澳门" },
            { "CN", "中国大陆" },
            { "JP", "日本" },
            { "KR", "韩国" },
            { "US", "美国" },
            { "CA", "加拿大" },
            { "GB", "英国" },
            { "UK", "英国" },
            { "DE", "德国" },
            { "FR", "法国" },
            { "NL", "荷兰" },
            { "AU", "澳大利亚" },
            { "NZ", "新西兰" },
            { "TH", "泰国" },
            { "VN", "越南" },
            { "ID", "印度尼西亚" },
            { "PH", "菲律宾" },
            { "IN", "印度" },
            { "RU", "俄罗斯" },
            { "TR", "土耳其" },
            { "BR", "巴西" },
            { "AR", "阿根廷" },
            { "CH", "瑞士" },
            { "SE", "瑞典" },
            { "NO", "挪威" },
            { "FI", "芬兰" },
            { "IT", "意大利" },
            { "ES", "西班牙" },
            { "IE", "爱尔兰" },
            { "PL", "波兰" },
            { "AE", "阿联酋" },
            { "IL", "以色列" },
            { "ZA", "南非" }
        };

        public static string ChineseName(string countryCode)
        {
            if (string.IsNullOrWhiteSpace(countryCode)) return null;
            string code = countryCode.Trim().ToUpperInvariant();
            string name;
            if (Map.TryGetValue(code, out name)) return name;
            try
            {
                RegionInfo info = new RegionInfo(code);
                return info.DisplayName;
            }
            catch
            {
                return null;
            }
        }

        public static string FormatLocation(string countryCode)
        {
            if (string.IsNullOrWhiteSpace(countryCode)) return "";
            string code = countryCode.Trim().ToUpperInvariant();
            string name = ChineseName(code);
            return string.IsNullOrEmpty(name) ? code : (name + " " + code);
        }
    }

    public static class IpValidator
    {
        public static string ParsePublicIp(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            IPAddress addr;
            if (!IPAddress.TryParse(raw.Trim(), out addr)) return null;
            if (!IsGlobalAddress(addr)) return null;
            return addr.ToString();
        }

        public static bool IsGlobalAddress(IPAddress addr)
        {
            if (addr == null) return false;
            if (addr.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = addr.GetAddressBytes();
                if (b[0] == 0) return false;                                     // 0.0.0.0/8
                if (b[0] == 10) return false;                                    // 10.0.0.0/8
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;      // 100.64.0.0/10 CGNAT
                if (b[0] == 127) return false;                                   // 127.0.0.0/8
                if (b[0] == 169 && b[1] == 254) return false;                    // 169.254.0.0/16
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;       // 172.16.0.0/12
                if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;         // 192.0.0.0/24
                if (b[0] == 192 && b[1] == 0 && b[2] == 2) return false;         // 192.0.2.0/24
                if (b[0] == 192 && b[1] == 168) return false;                    // 192.168.0.0/16
                if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;     // 198.18.0.0/15
                if (b[0] == 198 && b[1] == 51 && b[2] == 100) return false;      // 198.51.100.0/24
                if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;       // 203.0.113.0/24
                if (b[0] >= 224) return false;                                   // Multicast & Reserved
                return true;
            }
            if (addr.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (IPAddress.IsLoopback(addr) || addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal || addr.IsIPv6Multicast)
                    return false;
                byte[] b = addr.GetAddressBytes();
                if (b.All(x => x == 0)) return false;                            // ::
                if ((b[0] & 0xFE) == 0xFC) return false;                         // fc00::/7 ULA / fake-ip
                if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false; // 2001:db8::/32
                return true;
            }
            return false;
        }

        public static bool IsLocalAddress(IPAddress addr)
        {
            if (addr == null) return true;
            if (IPAddress.IsLoopback(addr)) return true;
            if (addr.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = addr.GetAddressBytes();
                return b[0] == 0 || b[0] == 127 || b[0] == 10
                    || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31);
            }
            if (addr.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal) return true;
                byte[] b = addr.GetAddressBytes();
                if (b.All(x => x == 0)) return true;
                return false;
            }
            return false;
        }
    }

    public class NetworkRouteInfo
    {
        public int InterfaceIndex { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public bool IsTun { get; set; }
        public string NextHop { get; set; }
        public uint Metric { get; set; }
    }

    public static class WindowsNetwork
    {
        private const int NO_ERROR = 0;
        private const int ERROR_INSUFFICIENT_BUFFER = 122;

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_IPFORWARDROW
        {
            public uint dwForwardDest;
            public uint dwForwardMask;
            public uint dwForwardPolicy;
            public uint dwForwardNextHop;
            public uint dwForwardIfIndex;
            public uint dwForwardType;
            public uint dwForwardProto;
            public uint dwForwardAge;
            public uint dwForwardNextHopAS;
            public uint dwForwardMetric1;
            public uint dwForwardMetric2;
            public uint dwForwardMetric3;
            public uint dwForwardMetric4;
            public uint dwForwardMetric5;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetIpForwardTable(IntPtr pIpForwardTable, ref int pdwSize, bool bOrder);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_IPNETROW
        {
            public uint dwIndex;
            public uint dwPhysAddrLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public byte[] bPhysAddr;
            public uint dwAddr;
            public uint dwType;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

        private static readonly string[] TunKeywords = new[]
        {
            "meta", "wintun", "mihomo", "clash", "utun", "sing-box", "wireguard", "tun", "tap-windows", "openvpn", "nekoray", "flclash", "v2ray"
        };

        public static bool IsTunAdapter(NetworkInterface nic)
        {
            if (nic == null) return false;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return true;
            string name = (nic.Name ?? "").ToLowerInvariant();
            string desc = (nic.Description ?? "").ToLowerInvariant();
            foreach (string kw in TunKeywords)
            {
                if (name == kw || name.Contains(kw) || desc.Contains(kw))
                {
                    // Avoid false positives on e.g. "Intel Ethernet"
                    if (kw == "tun" && !(name.StartsWith("tun") || name.Contains("utun") || desc.Contains("tunnel") || desc.Contains("wintun")))
                    {
                        continue;
                    }
                    return true;
                }
            }
            return false;
        }

        public static bool IsVirtualNonPhysical(NetworkInterface nic)
        {
            if (nic == null) return true;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) return true;
            if (IsTunAdapter(nic)) return true;
            string desc = (nic.Description ?? "").ToLowerInvariant();
            string name = (nic.Name ?? "").ToLowerInvariant();
            if (desc.Contains("loopback") || desc.Contains("virtualbox") || desc.Contains("vmware")
                || desc.Contains("hyper-v") || desc.Contains("npcap") || desc.Contains("wi-fi direct"))
            {
                return true;
            }
            if (name.StartsWith("vethernet")) return true;
            return false;
        }

        private static bool HasValidPhysicalIpv4(NetworkInterface nic)
        {
            try
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                if (props == null) return false;
                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = uni.Address.GetAddressBytes();
                    if (b[0] == 127) continue;
                    if (b[0] == 169 && b[1] == 254) continue; // APIPA
                    if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) continue; // Fake-IP / TUN
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static Dictionary<int, NetworkInterface> IndexAdapters()
        {
            Dictionary<int, NetworkInterface> map = new Dictionary<int, NetworkInterface>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        IPInterfaceProperties props = nic.GetIPProperties();
                        if (props == null) continue;
                        IPv4InterfaceProperties v4 = props.GetIPv4Properties();
                        if (v4 != null)
                        {
                            map[v4.Index] = nic;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return map;
        }

        private static List<MIB_IPFORWARDROW> ReadDefaultIpv4Routes()
        {
            List<MIB_IPFORWARDROW> result = new List<MIB_IPFORWARDROW>();
            int size = 0;
            int status = GetIpForwardTable(IntPtr.Zero, ref size, true);
            if (status != ERROR_INSUFFICIENT_BUFFER || size <= 0) return result;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                status = GetIpForwardTable(buffer, ref size, true);
                if (status != NO_ERROR) return result;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MIB_IPFORWARDROW));
                IntPtr rowPtr = new IntPtr(buffer.ToInt64() + 4);
                for (int i = 0; i < count; i++)
                {
                    MIB_IPFORWARDROW row = (MIB_IPFORWARDROW)Marshal.PtrToStructure(rowPtr, typeof(MIB_IPFORWARDROW));
                    if (row.dwForwardDest == 0 && row.dwForwardMask == 0)
                    {
                        result.Add(row);
                    }
                    rowPtr = new IntPtr(rowPtr.ToInt64() + rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return result;
        }

        public static NetworkRouteInfo GetBestInterfaceFor(string ipv4Address)
        {
            try
            {
                IPAddress ip;
                if (!IPAddress.TryParse(ipv4Address, out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
                uint dest = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
                uint ifIndex;
                if (GetBestInterface(dest, out ifIndex) != NO_ERROR) return null;
                Dictionary<int, NetworkInterface> adapters = IndexAdapters();
                NetworkInterface nic;
                if (!adapters.TryGetValue((int)ifIndex, out nic)) return null;
                NetworkRouteInfo info = new NetworkRouteInfo();
                info.InterfaceIndex = (int)ifIndex;
                info.Name = nic.Name;
                info.Description = nic.Description;
                info.IsTun = IsTunAdapter(nic);
                return info;
            }
            catch
            {
                return null;
            }
        }

        public static NetworkRouteInfo DetectPhysicalUplink(string preferredInterfaceName)
        {
            Dictionary<int, NetworkInterface> adapters = IndexAdapters();
            List<MIB_IPFORWARDROW> defaultRoutes = ReadDefaultIpv4Routes();
            List<NetworkRouteInfo> candidates = new List<NetworkRouteInfo>();

            foreach (MIB_IPFORWARDROW row in defaultRoutes)
            {
                int idx = (int)row.dwForwardIfIndex;
                NetworkInterface nic;
                if (!adapters.TryGetValue(idx, out nic)) continue;
                if (nic.OperationalStatus != OperationalStatus.Up) continue;

                IPAddress nextHop = new IPAddress(row.dwForwardNextHop);
                byte[] nh = nextHop.GetAddressBytes();
                if (nh[0] == 198 && (nh[1] == 18 || nh[1] == 19)) continue;

                bool explicitMatch = !string.IsNullOrWhiteSpace(preferredInterfaceName)
                    && !string.Equals(preferredInterfaceName, "auto", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(nic.Name, preferredInterfaceName, StringComparison.OrdinalIgnoreCase);

                if (!explicitMatch)
                {
                    if (IsVirtualNonPhysical(nic)) continue;
                    if (!HasValidPhysicalIpv4(nic)) continue;
                }

                NetworkRouteInfo candidate = new NetworkRouteInfo();
                candidate.InterfaceIndex = idx;
                candidate.Name = nic.Name;
                candidate.Description = nic.Description;
                candidate.IsTun = IsTunAdapter(nic);
                candidate.NextHop = nextHop.ToString();
                candidate.Metric = row.dwForwardMetric1;
                candidates.Add(candidate);
            }

            if (!string.IsNullOrWhiteSpace(preferredInterfaceName)
                && !string.Equals(preferredInterfaceName, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return candidates.FirstOrDefault(c => string.Equals(c.Name, preferredInterfaceName, StringComparison.OrdinalIgnoreCase));
            }

            return candidates.OrderBy(c => c.Metric).FirstOrDefault();
        }

        public static bool HasLocalIpv4Address(string ipv4)
        {
            IPAddress target;
            if (string.IsNullOrWhiteSpace(ipv4) || !IPAddress.TryParse(ipv4.Trim(), out target)) return false;
            if (IPAddress.IsLoopback(target)) return true;
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address.AddressFamily == AddressFamily.InterNetwork && uni.Address.Equals(target))
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool IsSameSlash24(IPAddress a, IPAddress b)
        {
            if (a == null || b == null) return false;
            if (a.AddressFamily != AddressFamily.InterNetwork || b.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] ba = a.GetAddressBytes();
            byte[] bb = b.GetAddressBytes();
            return ba[0] == bb[0] && ba[1] == bb[1] && ba[2] == bb[2];
        }

        public static bool HasActiveDynamicArpNeighbor(string adapterNameMatch)
        {
            if (string.IsNullOrWhiteSpace(adapterNameMatch)) return false;
            try
            {
                HashSet<int> matchingIfs = new HashSet<int>();
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.Name != null && nic.Name.IndexOf(adapterNameMatch, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        IPv4InterfaceProperties v4 = nic.GetIPProperties().GetIPv4Properties();
                        if (v4 != null) matchingIfs.Add(v4.Index);
                    }
                }
                if (matchingIfs.Count == 0) return false;

                int size = 0;
                GetIpNetTable(IntPtr.Zero, ref size, false);
                if (size <= 0) return false;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetIpNetTable(buffer, ref size, false) != NO_ERROR) return false;
                    int count = Marshal.ReadInt32(buffer);
                    int rowSize = Marshal.SizeOf(typeof(MIB_IPNETROW));
                    IntPtr ptr = new IntPtr(buffer.ToInt64() + 4);
                    for (int i = 0; i < count; i++)
                    {
                        MIB_IPNETROW row = (MIB_IPNETROW)Marshal.PtrToStructure(ptr, typeof(MIB_IPNETROW));
                        // dwType == 3 => MIB_IPNET_TYPE_DYNAMIC (real learned VM MAC)
                        if (row.dwType == 3 && matchingIfs.Contains((int)row.dwIndex))
                        {
                            byte[] addr = new IPAddress(row.dwAddr).GetAddressBytes();
                            if (addr[0] < 224 && addr[3] != 255 && !(addr[0] == 169 && addr[1] == 254))
                            {
                                return true;
                            }
                        }
                        ptr = new IntPtr(ptr.ToInt64() + rowSize);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch
            {
            }
            return false;
        }
    }

    public class TcpConnEntry
    {
        public int Pid { get; set; }
        public int State { get; set; }
        public IPAddress LocalAddress { get; set; }
        public int LocalPort { get; set; }
        public IPAddress RemoteAddress { get; set; }
        public int RemotePort { get; set; }
    }

    public static class WindowsTcpTable
    {
        public const int MIB_TCP_STATE_LISTEN = 2;
        public const int MIB_TCP_STATE_ESTAB = 5;
        private const int AF_INET = 2;
        private const int AF_INET6 = 23;
        private const int TCP_TABLE_OWNER_PID_ALL = 5;
        private const int NO_ERROR = 0;

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW_OWNER_PID
        {
            public uint dwState;
            public uint dwLocalAddr;
            public uint dwLocalPort;
            public uint dwRemoteAddr;
            public uint dwRemotePort;
            public uint dwOwningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCP6ROW_OWNER_PID
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] ucLocalAddr;
            public uint dwLocalScopeId;
            public uint dwLocalPort;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] ucRemoteAddr;
            public uint dwRemoteScopeId;
            public uint dwRemotePort;
            public uint dwState;
            public uint dwOwningPid;
        }

        private static int NetworkToHostPort(uint rawPort)
        {
            return ((int)(rawPort & 0xFF) << 8) | (int)((rawPort >> 8) & 0xFF);
        }

        public static List<TcpConnEntry> GetAllTcpConnections()
        {
            List<TcpConnEntry> list = new List<TcpConnEntry>();
            ReadIpv4(list);
            ReadIpv6(list);
            return list;
        }

        public static bool IsPortOwnedByPid(int port, int pid)
        {
            foreach (TcpConnEntry entry in GetAllTcpConnections())
            {
                if (entry.State == MIB_TCP_STATE_LISTEN
                    && entry.LocalPort == port
                    && entry.Pid == pid)
                {
                    return true;
                }
            }
            return false;
        }

        private static void ReadIpv4(List<TcpConnEntry> list)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 0) return;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != NO_ERROR)
                    return;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MIB_TCPROW_OWNER_PID));
                IntPtr ptr = new IntPtr(buffer.ToInt64() + 4);
                for (int i = 0; i < count; i++)
                {
                    MIB_TCPROW_OWNER_PID row = (MIB_TCPROW_OWNER_PID)Marshal.PtrToStructure(ptr, typeof(MIB_TCPROW_OWNER_PID));
                    TcpConnEntry entry = new TcpConnEntry();
                    entry.Pid = (int)row.dwOwningPid;
                    entry.State = (int)row.dwState;
                    entry.LocalAddress = new IPAddress(row.dwLocalAddr);
                    entry.LocalPort = NetworkToHostPort(row.dwLocalPort);
                    entry.RemoteAddress = new IPAddress(row.dwRemoteAddr);
                    entry.RemotePort = NetworkToHostPort(row.dwRemotePort);
                    list.Add(entry);
                    ptr = new IntPtr(ptr.ToInt64() + rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static void ReadIpv6(List<TcpConnEntry> list)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
            if (size <= 0) return;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0) != NO_ERROR)
                    return;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MIB_TCP6ROW_OWNER_PID));
                IntPtr ptr = new IntPtr(buffer.ToInt64() + 4);
                for (int i = 0; i < count; i++)
                {
                    MIB_TCP6ROW_OWNER_PID row = (MIB_TCP6ROW_OWNER_PID)Marshal.PtrToStructure(ptr, typeof(MIB_TCP6ROW_OWNER_PID));
                    TcpConnEntry entry = new TcpConnEntry();
                    entry.Pid = (int)row.dwOwningPid;
                    entry.State = (int)row.dwState;
                    entry.LocalAddress = new IPAddress(row.ucLocalAddr);
                    entry.LocalPort = NetworkToHostPort(row.dwLocalPort);
                    entry.RemoteAddress = new IPAddress(row.ucRemoteAddr);
                    entry.RemotePort = NetworkToHostPort(row.dwRemotePort);
                    list.Add(entry);
                    ptr = new IntPtr(ptr.ToInt64() + rowSize);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    public class ProcessRecord
    {
        public int Pid { get; set; }
        public int ParentPid { get; set; }
        public string Name { get; set; }
        public string ExecutablePath { get; set; }
        public string CommandLine { get; set; }
    }

    public static class ProcessInspector
    {
        public static List<ProcessRecord> ListProcesses()
        {
            List<ProcessRecord> results = new List<ProcessRecord>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process"))
                using (ManagementObjectCollection collection = searcher.Get())
                {
                    foreach (ManagementObject mo in collection)
                    {
                        try
                        {
                            ProcessRecord r = new ProcessRecord();
                            r.Pid = Convert.ToInt32(mo["ProcessId"], CultureInfo.InvariantCulture);
                            r.ParentPid = Convert.ToInt32(mo["ParentProcessId"], CultureInfo.InvariantCulture);
                            r.Name = mo["Name"] as string ?? "";
                            r.ExecutablePath = mo["ExecutablePath"] as string ?? "";
                            r.CommandLine = mo["CommandLine"] as string ?? "";
                            results.Add(r);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
            return results;
        }

        public static List<ProcessRecord> FindRootAppProcesses(List<ProcessRecord> all, string executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath)) return new List<ProcessRecord>();
            string targetFull = NormalizePath(executablePath);
            string appDir = NormalizePath(Path.GetDirectoryName(targetFull));
            Dictionary<int, ProcessRecord> byPid = new Dictionary<int, ProcessRecord>();
            foreach (ProcessRecord p in all)
            {
                byPid[p.Pid] = p;
            }

            List<ProcessRecord> roots = new List<ProcessRecord>();
            foreach (ProcessRecord p in all)
            {
                if (!string.Equals(NormalizePath(p.ExecutablePath), targetFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                string cmd = p.CommandLine ?? "";
                if (cmd.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                // Exclude helper workers spawned underneath an existing app tree
                bool hasAppAncestor = false;
                int cursor = p.ParentPid;
                HashSet<int> visited = new HashSet<int>();
                while (cursor > 0 && visited.Add(cursor))
                {
                    ProcessRecord parent;
                    if (!byPid.TryGetValue(cursor, out parent)) break;
                    string parentPath = NormalizePath(parent.ExecutablePath);
                    if (!string.IsNullOrEmpty(parentPath)
                        && parentPath.StartsWith(appDir + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAppAncestor = true;
                        break;
                    }
                    cursor = parent.ParentPid;
                }
                if (!hasAppAncestor)
                {
                    roots.Add(p);
                }
            }
            return roots;
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
            }
            catch
            {
                return path.Trim().Trim('"').TrimEnd('\\');
            }
        }
    }

    public static class JobObjectHelper
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static IntPtr CreateKillOnCloseJob()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;

            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)len))
                {
                    CloseHandle(job);
                    return IntPtr.Zero;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            return job;
        }

        public static void Assign(IntPtr job, Process process)
        {
            if (job == IntPtr.Zero || process == null) return;
            try
            {
                AssignProcessToJobObject(job, process.Handle);
            }
            catch
            {
            }
        }

        public static void Close(IntPtr job)
        {
            if (job != IntPtr.Zero)
            {
                CloseHandle(job);
            }
        }
    }

    public static class ClashControllerClient
    {
        public class ClashInfo
        {
            public string ClientTitle { get; set; }
            public string PipeName { get; set; }
            public string HttpBase { get; set; }
            public string Secret { get; set; }
            public Dictionary<string, object> Configs { get; set; }
        }

        public static ClashInfo Discover()
        {
            ClashInfo verge = DiscoverClashVerge();
            if (verge != null) return verge;

            ClashInfo party = DiscoverClashParty();
            if (party != null) return party;

            return null;
        }

        private static ClashInfo DiscoverClashVerge()
        {
            try
            {
                string[] pipes = Directory.GetFiles("\\\\.\\pipe\\");
                string matched = pipes.FirstOrDefault(p =>
                    p.IndexOf("verge-mihomo", StringComparison.OrdinalIgnoreCase) >= 0);
                if (string.IsNullOrEmpty(matched)) return null;

                string pipeName = matched.StartsWith("\\\\.\\pipe\\", StringComparison.OrdinalIgnoreCase)
                    ? matched.Substring("\\\\.\\pipe\\".Length)
                    : matched;

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string yamlPath = Path.Combine(appData, "io.github.clash-verge-rev.clash-verge-rev", "clash-verge.yaml");
                string secret = ReadYamlScalar(yamlPath, "secret");

                Dictionary<string, object> configs = QueryPipeJson(pipeName, secret, "/configs");
                if (configs == null) return null;

                ClashInfo info = new ClashInfo();
                info.ClientTitle = "Clash Verge";
                info.PipeName = pipeName;
                info.Secret = secret;
                info.Configs = configs;
                return info;
            }
            catch
            {
                return null;
            }
        }

        private static ClashInfo DiscoverClashParty()
        {
            try
            {
                string[] pipes = Directory.GetFiles("\\\\.\\pipe\\");
                string matched = pipes.FirstOrDefault(p =>
                    p.IndexOf("mihomo-party", StringComparison.OrdinalIgnoreCase) >= 0
                    || p.IndexOf("clash-party", StringComparison.OrdinalIgnoreCase) >= 0);
                if (string.IsNullOrEmpty(matched)) return null;

                string pipeName = matched.StartsWith("\\\\.\\pipe\\", StringComparison.OrdinalIgnoreCase)
                    ? matched.Substring("\\\\.\\pipe\\".Length)
                    : matched;

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string yamlPath = Path.Combine(appData, "mihomo-party", "work", "config.yaml");
                string secret = ReadYamlScalar(yamlPath, "secret");
                Dictionary<string, object> configs = QueryPipeJson(pipeName, secret, "/configs");
                if (configs == null) return null;

                ClashInfo info = new ClashInfo();
                info.ClientTitle = "Clash Party";
                info.PipeName = pipeName;
                info.Secret = secret;
                info.Configs = configs;
                return info;
            }
            catch
            {
                return null;
            }
        }

        public static Dictionary<string, object> Query(ClashInfo info, string path)
        {
            if (info == null) return null;
            if (!string.IsNullOrEmpty(info.PipeName))
            {
                return QueryPipeJson(info.PipeName, info.Secret, path);
            }
            return null;
        }

        private static string ReadYamlScalar(string path, string key)
        {
            try
            {
                if (!File.Exists(path)) return null;
                Regex rx = new Regex("^" + Regex.Escape(key) + "\\s*:\\s*(.+)$");
                using (StreamReader reader = new StreamReader(path, Encoding.UTF8))
                {
                    int limit = 200;
                    string line;
                    while (limit-- > 0 && (line = reader.ReadLine()) != null)
                    {
                        Match m = rx.Match(line);
                        if (m.Success)
                        {
                            return m.Groups[1].Value.Trim().Trim('\'', '"');
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public static Dictionary<string, object> QueryPipeJson(string pipeName, string secret, string path)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut))
                {
                    client.Connect(1500);
                    StringBuilder req = new StringBuilder();
                    req.Append("GET ").Append(path).Append(" HTTP/1.0\r\n");
                    req.Append("Host: localhost\r\n");
                    if (!string.IsNullOrEmpty(secret))
                    {
                        req.Append("Authorization: Bearer ").Append(secret).Append("\r\n");
                    }
                    req.Append("Connection: close\r\n\r\n");
                    byte[] reqBytes = Encoding.UTF8.GetBytes(req.ToString());
                    client.Write(reqBytes, 0, reqBytes.Length);
                    client.Flush();

                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int read;
                        while ((read = client.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, read);
                            if (ms.Length > 8 * 1024 * 1024) break;
                        }
                        string response = Encoding.UTF8.GetString(ms.ToArray());
                        int sep = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (sep < 0) return null;
                        string header = response.Substring(0, sep);
                        if (!header.StartsWith("HTTP/1.0 200", StringComparison.OrdinalIgnoreCase)
                            && !header.StartsWith("HTTP/1.1 200", StringComparison.OrdinalIgnoreCase))
                        {
                            return null;
                        }
                        string body = response.Substring(sep + 4);
                        return JsonHelper.ParseDict(body);
                    }
                }
            }
            catch
            {
                return null;
            }
        }
    }

    public static class CurlHelper
    {
        public static string CurlExecutable
        {
            get
            {
                string sysCurl = Path.Combine(Environment.SystemDirectory, "curl.exe");
                return File.Exists(sysCurl) ? sysCurl : "curl.exe";
            }
        }

        public static string QuoteArg(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length == 0) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(IEnumerable<string> args)
        {
            return string.Join(" ", args.Select(QuoteArg).ToArray());
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetEnvironmentStringsW();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FreeEnvironmentStringsW(IntPtr lpszEnvironmentBlock);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetEnvironmentVariableW(string lpName, string lpValue);

        /// <summary>
        /// Deduplicates case-colliding Win32 environment keys (e.g. HTTPS_PROXY + https_proxy)
        /// and strips ambient proxy variables at the native Win32 level so .NET 4.x
        /// ProcessStartInfo.EnvironmentVariables never throws ArgumentException.
        /// </summary>
        public static void SanitizeProcessEnvironment()
        {
            IntPtr block = GetEnvironmentStringsW();
            if (block == IntPtr.Zero) return;
            try
            {
                List<KeyValuePair<string, string>> entries = new List<KeyValuePair<string, string>>();
                IntPtr ptr = block;
                while (true)
                {
                    string entry = Marshal.PtrToStringUni(ptr);
                    if (string.IsNullOrEmpty(entry)) break;
                    ptr = new IntPtr(ptr.ToInt64() + (entry.Length + 1) * 2);
                    int eq = entry.IndexOf('=');
                    if (eq <= 0) continue; // skip Win32 drive pseudo-vars like "=C:=C:\..."
                    string name = entry.Substring(0, eq);
                    string val = entry.Substring(eq + 1);
                    entries.Add(new KeyValuePair<string, string>(name, val));
                }

                Dictionary<string, List<KeyValuePair<string, string>>> grouped =
                    new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> kv in entries)
                {
                    List<KeyValuePair<string, string>> list;
                    if (!grouped.TryGetValue(kv.Key, out list))
                    {
                        list = new List<KeyValuePair<string, string>>();
                        grouped[kv.Key] = list;
                    }
                    list.Add(kv);
                }

                foreach (KeyValuePair<string, List<KeyValuePair<string, string>>> grp in grouped)
                {
                    string keyLower = grp.Key;
                    bool strip = keyLower.EndsWith("_proxy", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(keyLower, "OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase);

                    if (strip)
                    {
                        foreach (KeyValuePair<string, string> item in grp.Value)
                        {
                            SetEnvironmentVariableW(item.Key, null);
                        }
                    }
                    else if (grp.Value.Count > 1)
                    {
                        KeyValuePair<string, string> keep = grp.Value[0];
                        foreach (KeyValuePair<string, string> item in grp.Value)
                        {
                            SetEnvironmentVariableW(item.Key, null);
                        }
                        SetEnvironmentVariableW(keep.Key, keep.Value);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                FreeEnvironmentStringsW(block);
            }
        }

        public static void ClearProxyEnv(ProcessStartInfo psi)
        {
            SanitizeProcessEnvironment();
            try
            {
                string[] keys = new string[psi.EnvironmentVariables.Count];
                psi.EnvironmentVariables.Keys.CopyTo(keys, 0);
                foreach (string key in keys)
                {
                    if (key.EndsWith("_proxy", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "OPENAI_API_KEY", StringComparison.OrdinalIgnoreCase))
                    {
                        psi.EnvironmentVariables.Remove(key);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
