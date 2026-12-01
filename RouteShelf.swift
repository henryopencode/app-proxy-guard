import AppKit
import SwiftUI

enum MonitorCondition: Equatable {
    case checking
    case ready
    case warning(String, key: String)

    var title: String {
        switch self {
        case .checking: "正在检查专用线路"
        case .ready: "保护已就绪"
        case let .warning(text, _): text
        }
    }

    var symbol: String {
        switch self {
        case .checking: "shield"
        case .ready: "checkmark.shield"
        case .warning: "exclamationmark.shield"
        }
    }

    var warningKey: String? {
        if case let .warning(_, key) = self { return key }
        return nil
    }

    func tint(in scheme: ColorScheme) -> Color {
        switch self {
        case .checking:
            .secondary
        case .ready:
            scheme == .dark ? Color(red: 0.34, green: 0.87, blue: 0.68)
                            : Color(red: 0.04, green: 0.46, blue: 0.34)
        case .warning:
            scheme == .dark ? Color(red: 1.0, green: 0.68, blue: 0.38)
                            : Color(red: 0.72, green: 0.33, blue: 0.04)
        }
    }
}

@MainActor
final class ShelfPresentation: ObservableObject {
    struct IPChange: Equatable {
        let appID: String
        let appName: String
        let ip: String
        let pinned: String
    }

    @Published var proposal: IPChange?
    @Published var condition: MonitorCondition = .checking
    @Published var expandedDisplay: Int?
}

@MainActor
private enum AppIconCache {
    private static var cache: [String: NSImage] = [:]

    static func icon(for profile: ProtectedAppProfile) -> NSImage? {
        if let cached = cache[profile.id] { return cached }
        let fm = FileManager.default
        let candidates = [profile.launcherURL, profile.appURL].compactMap { $0 }
        guard let url = candidates.first(where: { fm.fileExists(atPath: $0.path) }) else { return nil }
        let image = NSWorkspace.shared.icon(forFile: url.path)
        cache[profile.id] = image
        return image
    }
}

struct EdgeTab: View {
    static let width: CGFloat = 20
    static let height: CGFloat = 50

    @ObservedObject var presentation: ShelfPresentation
    let displayIndex: Int
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let shape = UnevenRoundedRectangle(topLeadingRadius: 9, bottomLeadingRadius: 9, style: .continuous)
        let accent = presentation.condition.tint(in: scheme)
        let isExpanded = presentation.expandedDisplay == displayIndex
        let isWarning = presentation.condition.warningKey != nil

        Image(systemName: presentation.condition.symbol)
            .font(.system(size: 11.5, weight: .semibold))
            .foregroundStyle(accent)
            .frame(width: Self.width, height: Self.height)
            .background {
                shape.fill(.regularMaterial)
                    .overlay {
                        if isExpanded || isWarning {
                            shape.fill(accent.opacity(scheme == .dark ? 0.16 : 0.11))
                        }
                    }
                    .overlay {
                        shape.strokeBorder(
                            isExpanded || isWarning
                                ? accent.opacity(scheme == .dark ? 0.45 : 0.35)
                                : .primary.opacity(scheme == .dark ? 0.18 : 0.15)
                        )
                    }
            }
            .clipShape(shape)
            .accessibilityHidden(true)
    }
}

struct RouteShelf: View {
    static let width: CGFloat = 400
    @ObservedObject var model: Monitor
    @ObservedObject var presentation: ShelfPresentation
    @Environment(\.colorScheme) private var scheme
    let onHeightChange: (CGFloat) -> Void

    private var accent: Color { model.condition.tint(in: scheme) }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 20, style: .continuous)
        VStack(alignment: .leading, spacing: 14) {
            header
            protectedSection
            globalSection
        }
        .padding(16)
        .frame(width: Self.width)
        .fixedSize(horizontal: false, vertical: true)
        .background {
            shape.fill(.regularMaterial)
                .overlay { shape.fill((scheme == .dark ? Color.black : Color.white).opacity(scheme == .dark ? 0.22 : 0.32)) }
                .overlay { shape.strokeBorder(.primary.opacity(scheme == .dark ? 0.14 : 0.11)) }
        }
        .clipShape(shape)
        .onGeometryChange(for: CGFloat.self, of: { $0.size.height.rounded(.up) }, action: onHeightChange)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("代理监控")
    }

    private var header: some View {
        HStack(spacing: 10) {
            Image(systemName: model.condition.symbol)
                .font(.system(size: 16.5, weight: .semibold))
                .foregroundStyle(accent)
                .frame(width: 34, height: 34)
                .background {
                    let badge = RoundedRectangle(cornerRadius: 10, style: .continuous)
                    badge.fill(accent.opacity(scheme == .dark ? 0.16 : 0.11))
                        .overlay { badge.strokeBorder(accent.opacity(scheme == .dark ? 0.28 : 0.20)) }
                }
                .accessibilityHidden(true)

            VStack(alignment: .leading, spacing: 2) {
                Text("代理监控")
                    .font(.system(size: 15.5, weight: .semibold))
                    .foregroundStyle(.primary)
                    .accessibilityAddTraits(.isHeader)
                Text(model.headerSummary)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(model.apps.isEmpty ? Color.secondary : accent)
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .help(model.headerSummary)
            }

            Spacer(minLength: 4)

            HStack(spacing: 4) {
                if model.reading {
                    Text("刷新中…")
                        .font(.system(size: 10.5))
                        .foregroundStyle(.tertiary)
                } else if let time = model.global.time {
                    Text(time.formatted(.dateTime.hour().minute().second()))
                        .font(.system(size: 10.5).monospacedDigit())
                        .foregroundStyle(.tertiary)
                }

                Button { model.refresh() } label: {
                    Group {
                        if model.reading {
                            ProgressView().controlSize(.small).scaleEffect(0.70)
                        } else {
                            Image(systemName: "arrow.clockwise").font(.system(size: 12.5, weight: .medium))
                        }
                    }
                    .frame(width: 28, height: 28)
                    .contentShape(Rectangle())
                }
                .buttonStyle(ShelfIconStyle())
                .disabled(model.reading)
                .accessibilityLabel("刷新状态")
                .help(model.global.time.map { "上次刷新于 \($0.formatted(.dateTime.hour().minute().second()))，点击立即刷新" }
                    ?? "刷新状态")
                .keyboardShortcut("r")
            }
            .fixedSize(horizontal: true, vertical: false)
        }
    }

    private var protectedSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                Text("受保护应用")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.secondary)
                Text("\(model.apps.count)")
                    .font(.system(size: 10, weight: .semibold).monospacedDigit())
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 5.5)
                    .padding(.vertical, 1.5)
                    .background(Capsule().fill(.primary.opacity(scheme == .dark ? 0.10 : 0.07)))
                Spacer(minLength: 4)
                if !model.apps.isEmpty {
                    Text("\(model.readyCount)/\(model.apps.count) 就绪")
                        .font(.system(size: 11, weight: .medium).monospacedDigit())
                        .foregroundStyle(model.warningApps.isEmpty ? Color.secondary : accent)
                }
            }
            .padding(.horizontal, 2)

            if model.apps.isEmpty {
                emptyProtectedPlaceholder
            } else if model.apps.count > 3 {
                ScrollView(.vertical, showsIndicators: true) {
                    appCards
                }
                .frame(maxHeight: 420)
            } else {
                appCards
            }
        }
    }

    private var appCards: some View {
        VStack(spacing: 10) {
            ForEach(model.apps) { app in
                ProtectedAppCard(
                    app: app,
                    proposal: presentation.proposal?.appID == app.id ? presentation.proposal : nil,
                    onLaunch: { model.launch(appID: app.id) },
                    onRestartProtected: { model.restartProtected(appID: app.id) },
                    onProposeIPChange: { ip, pinned in
                        presentation.proposal = .init(appID: app.id, appName: app.profile.name, ip: ip, pinned: pinned)
                    },
                    onDismissProposal: { presentation.proposal = nil },
                    onAcceptIPChange: { ip, pinned in
                        model.acceptChange(appID: app.id, ip: ip, pinned: pinned)
                        presentation.proposal = nil
                    }
                )
            }
        }
    }

    private var emptyProtectedPlaceholder: some View {
        let shape = RoundedRectangle(cornerRadius: 12, style: .continuous)
        return HStack(spacing: 8) {
            Image(systemName: "shield.slash")
                .font(.system(size: 13))
                .foregroundStyle(.secondary)
            Text("暂未配置受保护应用")
                .font(.system(size: 12))
                .foregroundStyle(.secondary)
            Spacer()
        }
        .padding(.horizontal, 13)
        .padding(.vertical, 12)
        .background {
            shape.fill(.primary.opacity(scheme == .dark ? 0.04 : 0.03))
                .overlay { shape.strokeBorder(.primary.opacity(0.08)) }
        }
    }

    private var globalSection: some View {
        let sample = model.global
        let shape = RoundedRectangle(cornerRadius: 12, style: .continuous)
        return VStack(alignment: .leading, spacing: 7) {
            Text("全局出口")
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 2)

            VStack(alignment: .leading, spacing: 5) {
                HStack(spacing: 6) {
                    Image(systemName: "globe")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Text(sample.system.title)
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(.primary.opacity(0.88))
                        .lineLimit(1)
                    Spacer(minLength: 4)
                    if let location = sample.exit?.location {
                        Text(location)
                            .font(.system(size: 11, weight: .medium))
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, 6.5)
                            .padding(.vertical, 1.5)
                            .background(Capsule().fill(.primary.opacity(scheme == .dark ? 0.08 : 0.06)))
                    }
                }

                IPLine(
                    address: sample.exit?.ip,
                    placeholder: model.reading ? "检测中…" : "未测得",
                    prominent: false
                )

                if !sample.system.detail.isEmpty {
                    DetailLine(text: sample.system.detail)
                }
                if let selection = sample.system.selection {
                    DetailLine(text: "默认策略：\(selection)")
                }
            }
            .padding(.horizontal, 13)
            .padding(.vertical, 10)
            .background {
                shape.fill(.primary.opacity(scheme == .dark ? 0.04 : 0.032))
                    .overlay { shape.strokeBorder(.primary.opacity(scheme == .dark ? 0.08 : 0.07)) }
            }
        }
    }
}

private struct ProtectedAppCard: View {
    let app: ProtectedAppState
    let proposal: ShelfPresentation.IPChange?
    let onLaunch: () -> Void
    let onRestartProtected: () -> Void
    let onProposeIPChange: (String, String) -> Void
    let onDismissProposal: () -> Void
    let onAcceptIPChange: (String, String) -> Void

    @Environment(\.colorScheme) private var scheme

    private var accent: Color { app.condition.tint(in: scheme) }
    private var isWarning: Bool { app.condition.warningKey != nil }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        let health = app.protection
        let exit = health.exit
        let lastKnown = exit == nil ? health.fallbackIP : nil

        VStack(alignment: .leading, spacing: 9) {
            cardHeader
            Rectangle()
                .fill(.primary.opacity(scheme == .dark ? 0.08 : 0.06))
                .frame(height: 1)

            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 5) {
                    Image(systemName: "point.3.connected.trianglepath.dotted")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(accent)
                        .accessibilityHidden(true)
                    Text(health.state == "ip_changed" ? "新出口" : "专用出口")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(.secondary)
                    Spacer(minLength: 4)
                    if let badge = exit?.location ?? lastKnown.map({ _ in "上次确认" }) {
                        Text(badge)
                            .font(.system(size: 11, weight: .medium))
                            .foregroundStyle(accent)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 1.5)
                            .background(Capsule().fill(accent.opacity(scheme == .dark ? 0.16 : 0.10)))
                    }
                }

                IPLine(
                    address: exit?.ip ?? lastKnown,
                    placeholder: health.state == "starting" ? "检测中…" : "未测得",
                    prominent: true,
                    dimmed: lastKnown != nil
                )

                telemetryRow
            }

            if !health.ready, exit != nil, let pin = health.pinnedIP {
                HStack(spacing: 6) {
                    Image(systemName: "pin.slash")
                        .font(.system(size: 11, weight: .medium))
                        .accessibilityHidden(true)
                    Text("原固定 IP")
                        .font(.system(size: 11.5, weight: .medium))
                    Text(pin)
                        .font(.system(size: 11.5, weight: .semibold, design: .monospaced))
                        .textSelection(.enabled)
                    Spacer(minLength: 0)
                }
                .foregroundStyle(accent)
                .padding(.horizontal, 9)
                .padding(.vertical, 6)
                .background {
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(accent.opacity(scheme == .dark ? 0.14 : 0.09))
                }
            }

            if let proposal {
                confirmationView(proposal)
            }

            if let message = app.message {
                Label(message, systemImage: "info.circle")
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.leading, 14)
        .padding(.trailing, 13)
        .padding(.vertical, 11)
        .background {
            shape.fill(scheme == .dark ? Color.white.opacity(0.055) : Color.white.opacity(0.74))
                .overlay {
                    shape.fill(accent.opacity(
                        scheme == .dark ? (isWarning ? 0.11 : 0.07)
                                        : (isWarning ? 0.07 : 0.04)
                    ))
                }
                .overlay {
                    shape.strokeBorder(accent.opacity(
                        scheme == .dark ? (isWarning ? 0.34 : 0.24)
                                        : (isWarning ? 0.28 : 0.20)
                    ))
                }
                .overlay(alignment: .leading) {
                    Capsule()
                        .fill(accent.opacity(0.84))
                        .frame(width: 2.5)
                        .padding(.leading, 1)
                        .padding(.vertical, 15)
                }
        }
        .shadow(color: Color.black.opacity(scheme == .dark ? 0.16 : 0.04), radius: 4, y: 1)
    }

    private var cardHeader: some View {
        let traffic = app.traffic
        let health = app.protection
        return HStack(spacing: 8) {
            AppIconBadge(profile: app.profile, tint: accent)

            HStack(spacing: 6) {
                Text(app.profile.name)
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(.primary)
                    .lineLimit(1)

                HStack(spacing: 4) {
                    Circle()
                        .fill(accent)
                        .frame(width: 5.5, height: 5.5)
                    Text(app.statusBadge)
                        .font(.system(size: 10.5, weight: .medium))
                        .foregroundStyle(accent)
                }
                .padding(.horizontal, 7)
                .padding(.vertical, 2.5)
                .background(Capsule().fill(accent.opacity(scheme == .dark ? 0.16 : 0.10)))
                .fixedSize(horizontal: true, vertical: false)
            }

            Spacer(minLength: 4)

            if health.state == "ip_changed", let ip = health.ip, let pin = health.pinnedIP {
                if proposal == nil {
                    Button("确认新 IP") {
                        onProposeIPChange(ip, pin)
                    }
                    .font(.system(size: 11.5, weight: .semibold))
                    .buttonStyle(AccentPillButtonStyle(tint: accent))
                }
            } else if traffic.running && !traffic.protectedLaunch {
                Button(action: onRestartProtected) {
                    HStack(spacing: 4) {
                        Image(systemName: "arrow.clockwise")
                            .font(.system(size: 9.5, weight: .semibold))
                        Text("保护重启")
                            .font(.system(size: 11.5, weight: .semibold))
                    }
                }
                .buttonStyle(AccentPillButtonStyle(tint: accent))
                .disabled(!app.canOpen)
                .help("安全退出当前未受保护进程，并通过专用代理重启 \(app.profile.name)")
                .accessibilityLabel("以保护代理重启 \(app.profile.name)")
            } else if !traffic.running {
                Button(action: onLaunch) {
                    HStack(spacing: 3.5) {
                        Image(systemName: "play.fill")
                            .font(.system(size: 8.5, weight: .semibold))
                        Text("启动")
                            .font(.system(size: 11.5, weight: .medium))
                    }
                }
                .buttonStyle(SubtlePillButtonStyle())
                .disabled(!app.canOpen)
                .help("通过专用代理启动 \(app.profile.name)")
                .accessibilityLabel("启动 \(app.profile.name)")
            }
        }
        .frame(minHeight: 26)
    }

    private var telemetryRow: some View {
        let traffic = app.traffic
        let node = app.settings?.node ?? "未配置专用节点"
        let trafficWarning = traffic.running && (!traffic.protectedLaunch || traffic.outsideCount > 0)
        return HStack(spacing: 8) {
            DetailLine(text: node)
                .layoutPriority(0)
            Spacer(minLength: 4)
            HStack(spacing: 4.5) {
                Circle()
                    .fill(
                        trafficWarning ? accent
                            : (app.protection.ready && traffic.running && traffic.tunCount > 0
                                ? accent.opacity(0.75)
                                : Color.secondary.opacity(0.42))
                    )
                    .frame(width: 5, height: 5)
                Text(connectionLabel(traffic))
                    .font(.system(size: 11.5, weight: trafficWarning ? .medium : .regular).monospacedDigit())
                    .foregroundStyle(trafficWarning ? accent : .secondary)
                    .lineLimit(1)
            }
            .fixedSize(horizontal: true, vertical: false)
            .layoutPriority(1)
        }
        .padding(.top, 1)
    }

    private func connectionLabel(_ traffic: AppTraffic) -> String {
        if !traffic.running { return "未运行" }
        if !traffic.protectedLaunch { return "未走专用代理" }
        if traffic.outsideCount > 0 { return "\(traffic.outsideCount) 条外部连接" }
        if traffic.tunCount > 0 { return "\(traffic.tunCount) 条专用连接" }
        return "暂无活动连接"
    }

    private func confirmationView(_ proposal: ShelfPresentation.IPChange) -> some View {
        let box = RoundedRectangle(cornerRadius: 10, style: .continuous)
        return VStack(alignment: .leading, spacing: 8) {
            Text("更换固定 IP？")
                .font(.system(size: 12.5, weight: .semibold))
            Text("复核 \(proposal.ip) 通过后才会恢复 \(proposal.appName) 连接。")
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                Spacer()
                Button("保持断网", action: onDismissProposal)
                    .font(.system(size: 11.5, weight: .medium))
                    .buttonStyle(SubtlePillButtonStyle())
                Button("使用新 IP") {
                    onAcceptIPChange(proposal.ip, proposal.pinned)
                }
                .font(.system(size: 11.5, weight: .semibold))
                .buttonStyle(AccentPillButtonStyle(tint: accent))
            }
        }
        .padding(10)
        .background {
            box.fill(.primary.opacity(scheme == .dark ? 0.06 : 0.04))
                .overlay { box.strokeBorder(accent.opacity(0.24)) }
        }
    }
}

private struct AppIconBadge: View {
    let profile: ProtectedAppProfile
    let tint: Color
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let iconShape = RoundedRectangle(cornerRadius: 6, style: .continuous)
        if let image = AppIconCache.icon(for: profile) {
            Image(nsImage: image)
                .resizable()
                .interpolation(.high)
                .aspectRatio(contentMode: .fit)
                .frame(width: 24, height: 24)
                .clipShape(iconShape)
                .overlay { iconShape.strokeBorder(.primary.opacity(scheme == .dark ? 0.14 : 0.10)) }
                .accessibilityHidden(true)
        } else {
            Image(systemName: profile.fallbackSymbol)
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(tint)
                .frame(width: 24, height: 24)
                .background {
                    iconShape.fill(tint.opacity(scheme == .dark ? 0.16 : 0.11))
                        .overlay { iconShape.strokeBorder(tint.opacity(0.20)) }
                }
                .accessibilityHidden(true)
        }
    }
}

private struct IPLine: View {
    let address: String?
    let placeholder: String
    let prominent: Bool
    var dimmed: Bool = false

    var body: some View {
        HStack(spacing: 6) {
            if let address {
                Text(address)
                    .font(.system(size: prominent ? 21.5 : 16,
                                  weight: prominent ? .semibold : .medium,
                                  design: .monospaced).monospacedDigit())
                    .tracking(prominent ? -0.2 : 0)
                    .foregroundStyle(dimmed ? Color.secondary : Color.primary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.62)
                Spacer(minLength: 0)
                CopyAddress(address: address)
            } else {
                Text(placeholder)
                    .font(.system(size: prominent ? 17 : 14.5, weight: .medium))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }
}

private struct DetailLine: View {
    let text: String

    var body: some View {
        Text(text)
            .font(.system(size: 11.5))
            .foregroundStyle(.secondary)
            .lineLimit(1)
            .truncationMode(.tail)
            .help(text)
    }
}

private struct CopyAddress: View {
    let address: String
    @State private var copied = false

    var body: some View {
        Button {
            NSPasteboard.general.clearContents()
            copied = NSPasteboard.general.setString(address, forType: .string)
        } label: {
            Image(systemName: copied ? "checkmark" : "document.on.document")
                .font(.system(size: 11.5, weight: .medium))
                .frame(width: 24, height: 23)
                .contentShape(Rectangle())
        }
        .buttonStyle(ShelfIconStyle())
        .foregroundStyle(.secondary)
        .accessibilityLabel(copied ? "已复制 IP" : "复制 \(address)")
        .help(copied ? "已复制" : "复制 IP")
        .task(id: copied) {
            guard copied else { return }
            try? await Task.sleep(for: .seconds(1.2))
            if !Task.isCancelled { copied = false }
        }
        .onChange(of: address) { copied = false }
    }
}

private struct ShelfIconStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        Icon(configuration: configuration)
    }

    private struct Icon: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var enabled
        @State private var hovering = false

        var body: some View {
            configuration.label
                .foregroundStyle(.secondary)
                .background {
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(.primary.opacity(configuration.isPressed ? 0.13 : (enabled && hovering ? 0.08 : 0)))
                }
                .onHover { hovering = $0 }
        }
    }
}

private struct SubtlePillButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        Pill(configuration: configuration)
    }

    private struct Pill: View {
        let configuration: Configuration
        @Environment(\.isEnabled) private var enabled
        @Environment(\.colorScheme) private var scheme
        @State private var hovering = false

        var body: some View {
            configuration.label
                .padding(.horizontal, 10)
                .padding(.vertical, 5)
                .foregroundStyle(enabled ? Color.primary : Color.secondary.opacity(0.6))
                .background {
                    let fillOpacity: Double = !enabled ? 0.04
                        : (configuration.isPressed ? 0.14 : (hovering ? 0.10 : (scheme == .dark ? 0.08 : 0.06)))
                    Capsule()
                        .fill(.primary.opacity(fillOpacity))
                        .overlay {
                            Capsule().strokeBorder(.primary.opacity(enabled ? (scheme == .dark ? 0.16 : 0.12) : 0.06))
                        }
                }
                .contentShape(Capsule())
                .onHover { hovering = $0 }
        }
    }
}

private struct AccentPillButtonStyle: ButtonStyle {
    let tint: Color

    func makeBody(configuration: Configuration) -> some View {
        Pill(configuration: configuration, tint: tint)
    }

    private struct Pill: View {
        let configuration: Configuration
        let tint: Color
        @Environment(\.isEnabled) private var enabled
        @Environment(\.colorScheme) private var scheme
        @State private var hovering = false

        var body: some View {
            configuration.label
                .padding(.horizontal, 10)
                .padding(.vertical, 5)
                .foregroundStyle(
                    !enabled ? Color.secondary.opacity(0.65)
                        : (scheme == .dark ? Color.black.opacity(0.90) : Color.white)
                )
                .background {
                    Capsule()
                        .fill(
                            !enabled ? Color.primary.opacity(0.06)
                                : tint.opacity(configuration.isPressed ? 0.80 : (hovering ? 0.92 : 1.0))
                        )
                }
                .contentShape(Capsule())
                .onHover { hovering = $0 }
        }
    }
}
