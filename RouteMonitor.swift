import AppKit
import Foundation
import OSLog
import ServiceManagement
import SwiftUI

private let traceURL = "https://www.cloudflare.com/cdn-cgi/trace"
private let healthLog = Logger(subsystem: "local.myaccont.route-monitor", category: "health")

struct TunnelSettings: Decodable, Equatable, Sendable {
    let node: String
    let interface: String
    let relayPort: Int
    var pinIP: Bool? = nil
    var country: String? = nil
    var pinsIP: Bool { pinIP ?? false }
    var expectedRegionName: String? {
        country.flatMap { Locale(identifier: "zh_Hans_CN").localizedString(forRegionCode: $0) }
    }
    var endpoint: String { "127.0.0.1:\(relayPort)" }
    var proxyURL: String { "http://\(endpoint)" }
    var argument: String { "--proxy-server=\(proxyURL)" }

    static func load(from directory: URL) -> Self? {
        guard let data = try? Data(contentsOf: directory.appendingPathComponent("monitor.json")) else { return nil }
        return try? JSONDecoder().decode(Self.self, from: data)
    }
}

struct ProtectedAppProfile: Identifiable, Equatable, Sendable {
    let id: String
    let name: String
    let bundleID: String
    let appURL: URL
    let launcherURL: URL?
    let executableName: String
    let supportDirectory: URL
    let callbackScheme: String?
    let expectedRegion: String?
    let fallbackSymbol: String

    var executablePath: String {
        appURL.path + "/Contents/MacOS/" + executableName
    }

    static var antigravity: Self {
        let support = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/AntigravityTunnel", isDirectory: true)
        return Self(
            id: "com.google.antigravity",
            name: "Antigravity",
            bundleID: "com.google.antigravity",
            appURL: support.appendingPathComponent("Original/Antigravity.app", isDirectory: true),
            launcherURL: URL(fileURLWithPath: "/Applications/Antigravity.app", isDirectory: true),
            executableName: "Antigravity",
            supportDirectory: support,
            callbackScheme: "antigravity",
            expectedRegion: "马来西亚",
            fallbackSymbol: "app.badge.checkmark"
        )
    }
}

struct ExitIP: Equatable, Sendable {
    let ip: String
    let country: String

    var location: String {
        let name = Locale(identifier: "zh_Hans_CN").localizedString(forRegionCode: country)
        return name.map { "\($0) \(country)" } ?? country
    }
}

struct SystemRoute: Equatable, Sendable {
    var title = "读取中"
    var detail = ""
    var selection: String?
    var proxyURL: String?
    var usesPAC = false
    var ports: Set<String> = []
}

struct AppTraffic: Equatable, Sendable {
    var running = false
    var protectedLaunch = false
    var tunCount = 0
    var outsideCount = 0
}

struct GlobalSample: Sendable {
    var system = SystemRoute()
    var exit: ExitIP?
    var time: Date?
}

struct Protection: Equatable, Sendable {
    // Keep the display and launch button in sync with route_guard.py's HEALTH_TTL.
    static let healthTTL: TimeInterval = 25

    private struct Record: Decodable {
        let state: String
        let observedAt: TimeInterval
        let ip: String?
        let country: String?
        let pinnedIP: String?
        let lastIP: String?
        let pinIP: Bool?
    }

    var state: String
    var ip: String?
    var country: String?
    var pinnedIP: String?
    var lastIP: String?
    var pinIP = false

    static func load(from directory: URL) -> Self {
        guard let data = try? Data(contentsOf: directory.appendingPathComponent("guard-status.json")) else {
            return Self(state: "guard_unavailable")
        }
        return decode(data, now: Date().timeIntervalSince1970)
    }

    static func decode(_ data: Data, now: TimeInterval) -> Self {
        guard let record = try? JSONDecoder().decode(Record.self, from: data) else {
            return Self(state: "guard_unavailable")
        }
        let age = now - record.observedAt
        let fallback = record.lastIP ?? record.ip
        guard age >= 0 && age < healthTTL else {
            return Self(state: "guard_stale", pinnedIP: record.pinnedIP, lastIP: fallback,
                        pinIP: record.pinIP ?? (record.pinnedIP != nil))
        }
        return Self(state: record.state, ip: record.ip, country: record.country,
                    pinnedIP: record.pinnedIP, lastIP: fallback,
                    pinIP: record.pinIP ?? (record.pinnedIP != nil))
    }

    var ready: Bool { state == "ready" }
    var fallbackIP: String? { pinnedIP ?? lastIP }
    var exit: ExitIP? {
        guard let ip, let country else { return nil }
        return ExitIP(ip: ip, country: country)
    }

    func title(expectedRegion: String? = nil) -> String {
        switch state {
        case "ready": "保护已就绪"
        case "starting": "正在检查专用线路"
        case "ip_changed": "已断网 · 出口 IP 变更"
        case "region_changed":
            expectedRegion.map { "已断网 · 出口不是\($0)" } ?? "已断网 · 出口地区异常"
        case "unreachable": "已断网 · 专用出口探测失败"
        case "tun_unavailable": "已断网 · 专用 TUN 不可用"
        case "pin_unavailable": "已断网 · 固定 IP 配置异常"
        case "guard_stale": "已断网 · 保护状态未更新"
        default: "已断网 · 保护服务不可用"
        }
    }

    var shortTitle: String {
        switch state {
        case "ready": "保护就绪"
        case "starting": "检测中"
        case "ip_changed": "IP 变更"
        case "region_changed": "地区异常"
        case "unreachable": "探测失败"
        case "tun_unavailable": "TUN 不可用"
        case "pin_unavailable": "配置异常"
        case "guard_stale": "状态未更新"
        default: "服务不可用"
        }
    }
}

struct ProtectedAppState: Identifiable, Equatable {
    let profile: ProtectedAppProfile
    var settings: TunnelSettings?
    var protection = Protection(state: "starting")
    var traffic = AppTraffic()
    var opening = false
    var message: String?

    var id: String { profile.id }

    var condition: MonitorCondition {
        if traffic.running && (!traffic.protectedLaunch || traffic.outsideCount > 0) {
            return traffic.protectedLaunch
                ? .warning("发现专用代理外的连接", key: "\(id):outside")
                : .warning("未受保护的启动", key: "\(id):unprotected_launch")
        }
        if protection.ready { return .ready }
        if protection.state == "starting" { return .checking }
        return .warning(
            protection.title(expectedRegion: settings?.expectedRegionName ?? profile.expectedRegion),
            key: "\(id):\(protection.state):\(protection.ip ?? "")"
        )
    }

    var statusBadge: String {
        if traffic.running && !traffic.protectedLaunch { return "未受保护" }
        if traffic.running && traffic.outsideCount > 0 { return "异常连接" }
        return protection.shortTitle
    }

    var canOpen: Bool { settings != nil && protection.ready && !opening }

    var isTransientStartupWarning: Bool {
        (protection.state == "guard_unavailable" || protection.state == "guard_stale") && !traffic.running
    }
}

private func command(_ program: String, _ args: [String]) -> String? {
    let child = Process()
    let pipe = Pipe()
    child.executableURL = URL(fileURLWithPath: program)
    child.arguments = args
    child.standardOutput = pipe
    child.standardError = FileHandle.nullDevice
    do { try child.run() } catch { return nil }
    let data = pipe.fileHandleForReading.readDataToEndOfFile()
    child.waitUntilExit()
    return child.terminationStatus == 0 ? String(data: data, encoding: .utf8) : nil
}

private func proxyInfo() -> [String: String] {
    let text = command("/usr/sbin/scutil", ["--proxy"]) ?? ""
    var result: [String: String] = [:]
    for line in text.split(separator: "\n") {
        let fields = line.components(separatedBy: " : ")
        if fields.count == 2 {
            result[fields[0].trimmingCharacters(in: .whitespaces)] = fields[1].trimmingCharacters(in: .whitespaces)
        }
    }
    return result
}

private func interfaceFor(_ address: String) -> String? {
    let text = command("/sbin/route", ["-n", "get", address]) ?? ""
    return text.split(separator: "\n")
        .first { $0.trimmingCharacters(in: .whitespaces).hasPrefix("interface:") }?
        .split(whereSeparator: { $0.isWhitespace }).last.map(String.init)
}

private func api(_ path: String, socket: String) -> [String: Any]? {
    guard FileManager.default.fileExists(atPath: socket),
          let text = command("/usr/bin/curl", ["--silent", "--fail", "--max-time", "3", "--noproxy", "*",
              "--unix-socket", socket, "http://localhost\(path)"]),
          let data = text.data(using: .utf8) else { return nil }
    return (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
}

private func processes() -> [(Int, String)] {
    (command("/bin/ps", ["-axo", "pid=,comm="]) ?? "").split(separator: "\n").compactMap { line in
        let fields = line.split(maxSplits: 1, whereSeparator: { $0.isWhitespace })
        guard fields.count == 2, let pid = Int(fields[0]) else { return nil }
        return (pid, String(fields[1]))
    }
}

private func httpTrace(_ proxy: String?, usePAC: Bool = false) -> ExitIP? {
    let text: String?
    if usePAC {
        // Let CFNetwork apply the system PAC for this destination.
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 7
        configuration.timeoutIntervalForResource = 9
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }
        let response = DispatchSemaphore(value: 0)
        let result = TraceResult()
        session.dataTask(with: URL(string: traceURL)!) { data, http, _ in
            if let data, (http as? HTTPURLResponse)?.statusCode == 200 {
                result.text = String(data: data, encoding: .utf8)
            }
            response.signal()
        }.resume()
        text = response.wait(timeout: .now() + 10) == .success ? result.text : nil
    } else {
        var args = ["-q", "--silent", "--fail", "--connect-timeout", "4", "--max-time", "8",
                    "--noproxy", proxy == nil ? "*" : ""]
        if let proxy { args += ["--proxy", proxy] }
        text = command("/usr/bin/curl", args + [traceURL])
    }
    guard let text else { return nil }
    var fields: [String: String] = [:]
    for line in text.split(separator: "\n") {
        let parts = line.split(separator: "=", maxSplits: 1)
        if parts.count == 2 { fields[String(parts[0])] = String(parts[1]) }
    }
    guard let ip = fields["ip"], let country = fields["loc"], ip.count <= 45,
          ip.allSatisfy({ $0.isHexDigit || $0 == "." || $0 == ":" }), country.count == 2 else { return nil }
    return ExitIP(ip: ip, country: country)
}

private final class TraceResult: @unchecked Sendable {
    var text: String?
}

private func systemRoute(processes: [(Int, String)]) -> SystemRoute {
    let info = proxyInfo()
    let https = info["HTTPSEnable"] == "1" ? (info["HTTPSProxy"], info["HTTPSPort"]) : (nil, nil)
    let http = info["HTTPEnable"] == "1" ? (info["HTTPProxy"], info["HTTPPort"]) : (nil, nil)
    let socks = info["SOCKSEnable"] == "1" ? (info["SOCKSProxy"], info["SOCKSPort"]) : (nil, nil)
    let endpoint = [https, http, socks].compactMap { host, port -> String? in
        guard let host, let port, UInt16(port) != nil else { return nil }
        let address = host.contains(":") ? "[\(host)]" : host
        return "\(address):\(port)"
    }.first
    let needsPAC = info["ProxyAutoConfigEnable"] == "1" || info["ProxyAutoDiscoveryEnable"] == "1"
    let proxy = endpoint.map { address in
        "\(https.0 == nil && http.0 == nil ? "socks5h" : "http")://\(address)"
    }
    let networkInterface = interfaceFor("104.16.124.96") ?? ""
    let isTun = networkInterface.hasPrefix("utun")
    let route = [isTun ? "TUN \(networkInterface)" : nil, needsPAC ? "系统 PAC" : endpoint]
        .compactMap { $0 }.joined(separator: "  ·  ")
    let ports = Set([https.1, http.1, socks.1].compactMap { $0 })
    let services = command("/usr/sbin/scutil", ["--nc", "list"]) ?? ""

    if let owner = processes.first(where: { $0.1 == "/Applications/Clash Party.app/Contents/MacOS/Clash Party" }) {
        let socket = "/tmp/mihomo-party-\(getuid())-\(owner.0).sock"
        if let data = api("/configs", socket: socket) {
            let corePorts = ["mixed-port", "port", "socks-port"].compactMap { data[$0] as? Int }.map(String.init)
            let tun = data["tun"] as? [String: Any]
            let localHosts: Set<String> = ["127.0.0.1", "localhost", "::1"]
            let proxyHosts = [https.0, http.0, socks.0].compactMap { $0 }
            let hasLocalHost = !localHosts.isDisjoint(with: proxyHosts)
            let byProxy = hasLocalHost && !ports.isDisjoint(with: corePorts)
            let byTun = Endpoint.isSameInterface(tun?["device"] as? String, networkInterface)
            if byProxy || byTun {
                let mode = (data["mode"] as? String ?? "").lowercased()
                let label = ["rule":"规则模式", "global":"全局模式", "direct":"直连模式"][mode]
                var selected: String?
                if mode == "direct" { selected = "DIRECT" }
                else {
                    let rules = api("/rules", socket: socket)?["rules"] as? [[String: Any]]
                    var key = mode == "global" ? "GLOBAL" :
                        rules?.last(where: { ($0["type"] as? String)?.lowercased() == "match" })?["proxy"] as? String
                    let proxies = api("/proxies", socket: socket)?["proxies"] as? [String: [String: Any]] ?? [:]
                    var seen = Set<String>()
                    while let name = key, seen.insert(name).inserted {
                        selected = name
                        key = proxies[name]?["now"] as? String
                        if key == "" { break }
                    }
                }
                return SystemRoute(title: "Clash Party", detail: [label, route.isEmpty ? nil : route].compactMap { $0 }.joined(separator: "  ·  "),
                                   selection: selected, proxyURL: proxy, usesPAC: needsPAC, ports: ports)
            }
        }
    }

    let active = services.split(separator: "\n").first { $0.contains("(Connected)") && $0.contains("[VPN:") }
    let vpnName = active.flatMap { line -> String? in
        let pieces = line.split(separator: "\"")
        return pieces.count > 1 ? String(pieces[1]) : nil
    }
    let title = vpnName ?? (endpoint != nil || needsPAC ? "系统代理" : (isTun ? "系统 TUN" : "直连"))
    return SystemRoute(title: title, detail: route.isEmpty ? networkInterface : route,
                       selection: nil, proxyURL: proxy, usesPAC: needsPAC, ports: ports)
}

private enum Endpoint {
    static func isSameInterface(_ device: String?, _ actual: String) -> Bool {
        device != nil && device == actual && actual.hasPrefix("utun")
    }
    static func isLocal(_ address: String) -> Bool {
        let host = address.split(separator: ":").first.map(String.init) ?? ""
        return address.hasPrefix("[::1]:") || address.hasPrefix("[fe80:") ||
            host.hasPrefix("127.") || host.hasPrefix("169.254.") || host.hasPrefix("192.168.") ||
            host.hasPrefix("10.") || (host.hasPrefix("172.") &&
                host.split(separator: ".").dropFirst().first.flatMap { Int($0) }.map { (16...31).contains($0) } == true)
    }
}

private func appTraffic(for profile: ProtectedAppProfile, settings: TunnelSettings?, system: SystemRoute,
                        processes: [(Int, String)]) -> AppTraffic {
    let pids = processes.filter { $0.1.hasPrefix(profile.appURL.path + "/Contents/") }
    guard let main = pids.first(where: { $0.1 == profile.executablePath }) else { return AppTraffic() }
    var result = AppTraffic(running: true)
    let args = command("/bin/ps", ["-p", String(main.0), "-o", "command="]) ?? ""
    result.protectedLaunch = settings.map { args.contains($0.argument) } ?? false
    let pidList = pids.map { String($0.0) }.joined(separator: ",")
    let tcp = command("/usr/sbin/lsof", ["-nP", "-a", "-p", pidList, "-iTCP", "-sTCP:ESTABLISHED", "-Fn"]) ?? ""
    let udp = command("/usr/sbin/lsof", ["-nP", "-a", "-p", pidList, "-iUDP", "-Fn"]) ?? ""
    var via = Set<String>()
    var outside = Set<String>()
    for item in (tcp + "\n" + udp).split(separator: "\n") where item.hasPrefix("n") {
        let end = item.dropFirst().components(separatedBy: "->")
        guard end.count == 2 else { continue }
        if end[1] == settings?.endpoint, let port = end[0].split(separator: ":").last {
            via.insert(String(port))
        } else if !Endpoint.isLocal(end[1]) || ((end[1].hasPrefix("127.0.0.1:") || end[1].hasPrefix("[::1]:"))
            && end[1].split(separator: ":").last.map({ system.ports.contains(String($0)) }) == true) {
            outside.insert(end.joined(separator: "->"))
        }
    }
    result.tunCount = via.count
    result.outsideCount = outside.count
    return result
}

private func sampleGlobal() -> GlobalSample {
    let global = systemRoute(processes: processes())
    return GlobalSample(system: global, exit: httpTrace(global.proxyURL, usePAC: global.usesPAC), time: .now)
}

@MainActor
final class Monitor: ObservableObject {
    @Published var global = GlobalSample()
    @Published var apps: [ProtectedAppState]
    @Published var reading = false
    var onConditionChange: ((MonitorCondition) -> Void)?
    var onWarning: (() -> Void)?
    var onLaunchFailure: (() -> Void)?
    private var lastCondition = MonitorCondition.checking
    private var lastWarning: String?
    private let startedAt = ProcessInfo.processInfo.systemUptime
    private var watching = false
    private var timer: Timer?

    init(profiles: [ProtectedAppProfile] = [.antigravity]) {
        self.apps = profiles.map { profile in
            ProtectedAppState(profile: profile, settings: TunnelSettings.load(from: profile.supportDirectory))
        }
    }

    func start() {
        refresh()
        tick()
        let timer = Timer(timeInterval: 1, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.tick() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    private func tick() {
        updateProtections()
        let now = Date.now
        if global.time.map({ now.timeIntervalSince($0) >= 20 }) ?? true { refresh() }
        warnIfNeeded()
        guard !watching else { return }
        watching = true
        let snapshots = apps.map { ($0.id, $0.profile, $0.settings) }
        let system = global.system
        Task {
            let samples = await Task.detached(priority: .utility) { () -> [(String, AppTraffic)] in
                let procs = processes()
                return snapshots.map { id, profile, settings in
                    (id, appTraffic(for: profile, settings: settings, system: system, processes: procs))
                }
            }.value
            for (id, sample) in samples {
                if let index = apps.firstIndex(where: { $0.id == id }), apps[index].traffic != sample {
                    apps[index].traffic = sample
                }
            }
            watching = false
            warnIfNeeded()
        }
    }

    private func updateProtections() {
        for index in apps.indices {
            let next = Protection.load(from: apps[index].profile.supportDirectory)
            guard next != apps[index].protection else { continue }
            let previousState = apps[index].protection.state
            if next.state != previousState {
                let name = apps[index].profile.name
                healthLog.notice("Dedicated check [\(name, privacy: .public)]: \(previousState, privacy: .public) → \(next.state, privacy: .public)")
                if next.ready && apps[index].message == "正在复核新出口…" {
                    apps[index].message = nil
                }
            }
            apps[index].protection = next
        }
    }

    var readyCount: Int { apps.filter { $0.condition == .ready }.count }

    var warningApps: [ProtectedAppState] { apps.filter { $0.condition.warningKey != nil } }

    var condition: MonitorCondition {
        guard !apps.isEmpty else { return .ready }
        let warnings = warningApps
        if !warnings.isEmpty {
            if warnings.count == 1, let first = warnings.first {
                if apps.count > 1 {
                    return .warning("\(first.profile.name) · \(first.condition.title)", key: first.condition.warningKey ?? first.id)
                }
                return first.condition
            }
            let combinedKey = warnings.compactMap(\.condition.warningKey).sorted().joined(separator: "|")
            return .warning("\(warnings.count) 个应用保护异常", key: combinedKey)
        }
        if apps.contains(where: { $0.condition == .checking }) { return .checking }
        return .ready
    }

    var headerSummary: String {
        if apps.isEmpty { return "暂未配置受保护应用" }
        switch condition {
        case .ready:
            return apps.count == 1 ? "保护已就绪" : "全部 \(apps.count) 项保护已就绪"
        case .checking:
            return "正在检查专用线路"
        case let .warning(text, _):
            return text
        }
    }

    private func warnIfNeeded() {
        let condition = condition
        if condition != lastCondition {
            lastCondition = condition
            onConditionChange?(condition)
        }
        // At login the monitor may start before tunnels have published their first sample.
        let warnings = warningApps
        if !warnings.isEmpty,
           warnings.allSatisfy(\.isTransientStartupWarning),
           ProcessInfo.processInfo.systemUptime - startedAt < 15 { return }
        let warning = condition.warningKey
        if warning != lastWarning {
            if let warning, warning.contains(":outside") || warning.contains(":unprotected_launch") {
                healthLog.notice("App connection check: \(warning, privacy: .public)")
            }
            if warning != nil { onWarning?() }
        }
        lastWarning = warning
    }

    func refresh() {
        updateProtections()
        warnIfNeeded()
        guard !reading else { return }
        reading = true
        Task {
            global = await Task.detached(priority: .utility) { sampleGlobal() }.value
            reading = false
        }
    }

    func launch(appID: String? = nil, urls: [URL] = []) {
        guard let index = apps.firstIndex(where: { appID == nil || $0.id == appID }) else { return }
        guard !apps[index].opening else { return }
        updateProtections()
        let profile = apps[index].profile
        apps[index].message = nil
        guard let config = apps[index].settings, apps[index].protection.ready else {
            apps[index].message = "专用线路恢复后再启动 \(profile.name)。"
            warnIfNeeded()
            onLaunchFailure?()
            return
        }
        let arguments = [config.argument,
            "--proxy-bypass-list=<-loopback>;localhost;127.0.0.1;[::1]",
            "--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"]
        let active = NSRunningApplication.runningApplications(withBundleIdentifier: profile.bundleID)
            .first { !$0.isTerminated }
        if let active {
            let actual = command("/bin/ps", ["-p", String(active.processIdentifier), "-o", "command="]) ?? ""
            guard actual.contains(config.argument) else {
                apps[index].message = "检测到未受保护的 \(profile.name)，可点击「保护重启」接入专用代理。"
                onLaunchFailure?()
                return
            }
            if urls.isEmpty {
                active.activate()
                return
            }
        }
        let targetID = profile.id
        apps[index].opening = true
        let workspace = NSWorkspace.OpenConfiguration()
        workspace.activates = true
        workspace.arguments = arguments
        let endpoint = config.proxyURL
        let bypass = "localhost,127.0.0.1,::1"
        workspace.environment = ["HTTP_PROXY": endpoint, "HTTPS_PROXY": endpoint, "ALL_PROXY": endpoint,
                                 "http_proxy": endpoint, "https_proxy": endpoint, "all_proxy": endpoint,
                                 "NO_PROXY": bypass, "no_proxy": bypass, "NODE_USE_ENV_PROXY": "1"]
        let completion: @Sendable (NSRunningApplication?, Error?) -> Void = { _, error in
            Task { @MainActor in
                if let idx = self.apps.firstIndex(where: { $0.id == targetID }) {
                    self.apps[idx].opening = false
                    self.apps[idx].message = error == nil ? nil : "\(profile.name) 启动失败。请在「应用程序」重新打开。"
                }
                if error != nil { self.onLaunchFailure?() }
                self.tick()
            }
        }
        if !urls.isEmpty {
            NSWorkspace.shared.open(urls, withApplicationAt: profile.appURL, configuration: workspace,
                                    completionHandler: completion)
        } else {
            NSWorkspace.shared.openApplication(at: profile.appURL, configuration: workspace,
                                               completionHandler: completion)
        }
    }

    func restartProtected(appID: String) {
        guard let index = apps.firstIndex(where: { $0.id == appID }) else { return }
        guard !apps[index].opening else { return }
        updateProtections()
        let profile = apps[index].profile
        apps[index].message = nil
        guard apps[index].settings != nil, apps[index].protection.ready else {
            apps[index].message = "专用线路恢复后再重启 \(profile.name)。"
            warnIfNeeded()
            onLaunchFailure?()
            return
        }
        let runningApps = NSRunningApplication.runningApplications(withBundleIdentifier: profile.bundleID)
            .filter { !$0.isTerminated }
        guard !runningApps.isEmpty else {
            launch(appID: appID)
            return
        }
        let targetID = profile.id
        apps[index].opening = true
        apps[index].message = "正在安全退出 \(profile.name) 并以保护代理重启…"
        for app in runningApps {
            _ = app.terminate()
        }
        Task { @MainActor in
            var terminated = false
            for _ in 0..<40 {
                try? await Task.sleep(for: .milliseconds(200))
                let remaining = NSRunningApplication.runningApplications(withBundleIdentifier: profile.bundleID)
                    .filter { !$0.isTerminated }
                if remaining.isEmpty {
                    terminated = true
                    break
                }
            }
            guard let idx = self.apps.firstIndex(where: { $0.id == targetID }) else { return }
            self.apps[idx].opening = false
            if terminated {
                try? await Task.sleep(for: .milliseconds(250))
                self.launch(appID: targetID)
            } else {
                self.apps[idx].message = "未能自动退出 \(profile.name)，请先手动 ⌘Q 退出后重试。"
                self.onLaunchFailure?()
                self.tick()
            }
        }
    }

    func acceptChange(appID: String, ip: String, pinned: String) {
        guard let index = apps.firstIndex(where: { $0.id == appID }) else { return }
        let directory = apps[index].profile.supportDirectory
        let current = Protection.load(from: directory)
        guard current.state == "ip_changed", current.ip == ip, current.pinnedIP == pinned else {
            apps[index].message = "出口又发生了变化，请重新确认。"
            tick()
            return
        }
        do {
            let data = try JSONEncoder().encode(["ip": ip, "pinnedIP": pinned])
            try data.write(to: directory.appendingPathComponent("accept-ip.json"), options: .atomic)
            apps[index].message = "正在复核新出口…"
        } catch {
            apps[index].message = "未能保存确认，仍保持断网。"
        }
    }
}

@MainActor
private enum LoginLaunch {
    private static let defaultSet = "didSetDefaultLoginItem"
    private static let installedURL = URL(fileURLWithPath: "/Applications/代理监控.app", isDirectory: true)

    static var service: SMAppService { .mainApp }

    static func enableByDefault() {
        guard Bundle.main.bundleURL.path == installedURL.path,
              !UserDefaults.standard.bool(forKey: defaultSet) else { return }
        do {
            if service.status == .notRegistered || service.status == .notFound {
                try service.register()
            }
            UserDefaults.standard.set(true, forKey: defaultSet)
        } catch {
            NSLog("代理监控：无法启用开机自启。%@", error.localizedDescription)
        }
    }

    static func toggle() throws {
        switch service.status {
        case .enabled: try service.unregister()
        case .requiresApproval: SMAppService.openSystemSettingsLoginItems()
        default: try service.register()
        }
        UserDefaults.standard.set(true, forKey: defaultSet)
    }

    static func unregister() throws {
        if service.status == .enabled || service.status == .requiresApproval {
            try service.unregister()
        }
        UserDefaults.standard.removeObject(forKey: defaultSet)
    }
}

@MainActor
final class MonitorApplication: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let model = Monitor()
    private lazy var shelf = EdgeShelf(model: model)
    private var statusItem: NSStatusItem?
    private var loginItem: NSMenuItem?
    private var isReady = false
    private var pendingLaunch: URL?

    func applicationDidFinishLaunching(_ notification: Notification) {
        configureStatusMenu()
        model.onConditionChange = { [weak self] in self?.setCondition($0) }
        model.onLaunchFailure = { [weak self] in self?.shelf.showWarning() }
        model.onWarning = { [weak self] in
            self?.shelf.showWarning()
            NSSound.beep()
        }
        shelf.start()
        model.start()
        isReady = true
        if let url = pendingLaunch {
            pendingLaunch = nil
            launch(url)
        }
        LoginLaunch.enableByDefault()
    }

    func applicationDidChangeScreenParameters(_ notification: Notification) {
        if isReady { shelf.updateScreens() }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if model.condition.warningKey == nil { shelf.showManually() }
        else { shelf.showWarning() }
        return false
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        for url in urls where url.scheme == "antigravity-protected" && url.host == "launch" {
            if isReady { launch(url) } else { pendingLaunch = url }
        }
    }

    private func launch(_ url: URL) {
        let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []
        let requestedApp = items.first(where: { $0.name == "app" })?.value ?? ProtectedAppProfile.antigravity.id
        let allowedScheme = model.apps.first(where: { $0.id == requestedApp })?.profile.callbackScheme?.lowercased()
        let callbacks = items.compactMap { item -> URL? in
            guard item.name == "callback", let raw = item.value, let candidate = URL(string: raw),
                  let allowedScheme, candidate.scheme?.lowercased() == allowedScheme else { return nil }
            return candidate
        }
        let files = items.compactMap { item -> URL? in
            guard item.name == "file", let path = item.value, !path.isEmpty,
                  FileManager.default.fileExists(atPath: path) else { return nil }
            return URL(fileURLWithPath: path)
        }
        model.launch(appID: requestedApp, urls: callbacks + files)
    }

    private func configureStatusMenu() {
        let status = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        let menu = NSMenu()
        let show = menu.addItem(withTitle: "显示代理监控", action: #selector(showShelf), keyEquivalent: "")
        show.target = self
        let login = menu.addItem(withTitle: "开机自启", action: #selector(toggleLogin), keyEquivalent: "")
        login.target = self
        menu.addItem(.separator())
        let quit = menu.addItem(withTitle: "退出代理监控", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        quit.target = NSApp
        menu.delegate = self
        status.menu = menu
        self.statusItem = status
        loginItem = login
        setCondition(.checking)
    }

    private func setCondition(_ condition: MonitorCondition) {
        shelf.updateCondition(condition)
        let description = "代理监控 · \(condition.title)"
        let image = NSImage(systemSymbolName: condition.symbol, accessibilityDescription: description)
        image?.isTemplate = true
        statusItem?.button?.image = image
        statusItem?.button?.setAccessibilityLabel(description)
        statusItem?.button?.toolTip = description
    }

    func menuWillOpen(_ menu: NSMenu) {
        let status = LoginLaunch.service.status
        loginItem?.title = status == .requiresApproval ? "允许开机自启…" : "开机自启"
        loginItem?.state = status == .enabled ? .on : .off
    }

    @objc private func showShelf() { shelf.showManually() }

    @objc private func toggleLogin() {
        do { try LoginLaunch.toggle() }
        catch {
            let alert = NSAlert()
            alert.messageText = "无法更改开机自启"
            alert.informativeText = error.localizedDescription
            alert.addButton(withTitle: "打开登录项设置")
            alert.addButton(withTitle: "取消")
            NSApp.activate()
            if alert.runModal() == .alertFirstButtonReturn { SMAppService.openSystemSettingsLoginItems() }
        }
    }
}

@main
enum RouteMonitorProgram {
    @MainActor
    static func main() {
        switch CommandLine.arguments.dropFirst().first {
        case "--login-status":
            switch LoginLaunch.service.status {
            case .enabled: print("enabled")
            case .requiresApproval: print("requiresApproval")
            default: print("disabled")
            }
            return
        case "--unregister-login":
            do { try LoginLaunch.unregister() }
            catch {
                NSLog("代理监控：无法移除登录项。%@", error.localizedDescription)
                exit(1)
            }
            return
        default: break
        }
        let app = NSApplication.shared
        let delegate = MonitorApplication()
        app.setActivationPolicy(.accessory)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}
