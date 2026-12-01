import AppKit
import SwiftUI

@MainActor
final class EdgeShelf {
    @MainActor private struct Display {
        let screen: NSScreen
        let tab: NSRect

        init(_ screen: NSScreen) {
            self.screen = screen
            let visible = screen.visibleFrame
            tab = NSRect(
                x: visible.maxX - EdgeTab.width,
                y: visible.maxY - visible.height * 0.30 - EdgeTab.height / 2,
                width: EdgeTab.width,
                height: EdgeTab.height
            )
        }

        var trigger: NSRect { tab.insetBy(dx: -5, dy: -7).intersection(screen.frame) }

        func panelFrame(height: CGFloat) -> NSRect {
            let visible = screen.visibleFrame
            let clampedHeight = min(height, max(120, visible.height - 16))
            let top = min(visible.maxY - 8, max(tab.maxY + 4, visible.minY + clampedHeight + 8))
            return NSRect(
                x: tab.minX - RouteShelf.width - 5,
                y: top - clampedHeight,
                width: RouteShelf.width,
                height: clampedHeight
            )
        }
    }

    private enum Entry { case hover, manual, warning }

    private let presentation = ShelfPresentation()
    private let panel = ShelfPanel(role: .shelf)
    private var tabs: [ShelfPanel] = []
    private var displays: [Display] = []
    private var timer: Timer?
    private var height: CGFloat = 340
    private var active: Int?
    private var candidate: (index: Int, since: TimeInterval)?
    private var awaySince: TimeInterval?
    private var arrivalDeadline: TimeInterval?
    private var suppressed = false
    private var motionID = 0

    init(model: Monitor) {
        let hosting = ShelfHostingView(rootView: RouteShelf(model: model, presentation: presentation) { [weak self] height in
            self?.resize(to: height)
        })
        panel.contentView = hosting
        panel.onEscape = { [weak self] in
            guard let self else { return }
            if self.presentation.proposal != nil { self.presentation.proposal = nil }
            else { self.hide() }
        }
    }

    func start() {
        updateScreens()
        // A dwell can end while the pointer is stationary and another app has focus.
        let timer = Timer(timeInterval: 1.0 / 30, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    func updateScreens() {
        hide(animated: false)
        tabs.forEach { $0.orderOut(nil) }
        displays = NSScreen.screens.map(Display.init)
        tabs = displays.enumerated().map { index, display in
            let window = ShelfPanel(role: .edgeTab)
            window.contentView = NSHostingView(rootView: EdgeTab(presentation: presentation, displayIndex: index))
            window.setFrame(display.tab, display: true)
            window.orderFrontRegardless()
            return window
        }
    }

    func updateCondition(_ condition: MonitorCondition) {
        if presentation.condition != condition { presentation.condition = condition }
    }

    func showManually() {
        if let index = currentDisplay() { present(index, from: .manual) }
    }

    func showWarning() {
        if let index = active ?? currentDisplay() { present(index, from: .warning) }
    }

    private func currentDisplay() -> Int? {
        let pointer = NSEvent.mouseLocation
        return displays.firstIndex { NSMouseInRect(pointer, $0.screen.frame, false) } ?? displays.indices.first
    }

    private func tick() {
        let pointer = NSEvent.mouseLocation
        let now = ProcessInfo.processInfo.systemUptime
        let hot = displays.firstIndex { NSMouseInRect(pointer, $0.trigger, false) }
        if hot == nil { suppressed = false }

        if let active {
            let display = displays[active]
            let body = display.panelFrame(height: height).insetBy(dx: -4, dy: -4)
            if NSMouseInRect(pointer, body, false) || NSMouseInRect(pointer, display.trigger, false) {
                arrivalDeadline = nil
                awaySince = nil
            } else if let arrivalDeadline, now < arrivalDeadline {
                // An explicit open or warning gives the pointer time to reach the panel.
                return
            } else if let awaySince, now - awaySince >= 0.38 {
                hide()
            } else if awaySince == nil {
                awaySince = now
            }
            return
        }

        guard let hot, !suppressed, NSEvent.pressedMouseButtons == 0 else {
            candidate = nil
            return
        }
        if let candidate, candidate.index == hot {
            if now - candidate.since >= 0.15 { present(hot, from: .hover) }
        } else {
            candidate = (hot, now)
        }
    }

    private func present(_ index: Int, from entry: Entry) {
        if active == index {
            if entry == .manual { panel.makeKey() }
            return
        }
        let wasVisible = active != nil
        active = index
        presentation.expandedDisplay = index
        candidate = nil
        awaySince = nil
        let now = ProcessInfo.processInfo.systemUptime
        arrivalDeadline = switch entry {
        case .hover: nil
        case .manual: now + 4
        case .warning: now + 6
        }
        motionID += 1

        panel.ignoresMouseEvents = false
        panel.contentView?.layoutSubtreeIfNeeded()
        let fittingHeight = panel.contentView?.fittingSize.height ?? 0
        if fittingHeight > 0 { height = fittingHeight.rounded(.up) }
        let target = displays[index].panelFrame(height: height)
        if wasVisible {
            panel.setFrame(target, display: true)
            panel.orderFrontRegardless()
        } else {
            let animate = motionAllowed
            panel.setFrame(animate ? target.offsetBy(dx: 12, dy: 0) : target, display: true)
            panel.alphaValue = animate ? 0 : 1
            panel.orderFrontRegardless()
            if animate {
                NSAnimationContext.runAnimationGroup { context in
                    context.duration = 0.18
                    context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                    panel.animator().setFrame(target, display: true)
                    panel.animator().alphaValue = 1
                }
            }
        }
        if entry == .manual { panel.makeKey() }
    }

    private func hide(animated: Bool = true) {
        candidate = nil
        awaySince = nil
        arrivalDeadline = nil
        active = nil
        presentation.expandedDisplay = nil
        presentation.proposal = nil
        let pointer = NSEvent.mouseLocation
        suppressed = displays.contains { NSMouseInRect(pointer, $0.trigger, false) }
        motionID += 1
        let dismissal = motionID
        panel.ignoresMouseEvents = true
        guard panel.isVisible, animated, motionAllowed else {
            panel.orderOut(nil)
            return
        }
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.13
            context.timingFunction = CAMediaTimingFunction(name: .easeIn)
            panel.animator().alphaValue = 0
            panel.animator().setFrame(panel.frame.offsetBy(dx: 10, dy: 0), display: true)
        } completionHandler: { [weak self] in
            Task { @MainActor in
                guard let self, self.motionID == dismissal else { return }
                self.panel.orderOut(nil)
            }
        }
    }

    private var motionAllowed: Bool { !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }

    private func resize(to newHeight: CGFloat) {
        guard height != newHeight else { return }
        height = newHeight
        guard let active else { return }
        panel.setFrame(displays[active].panelFrame(height: height), display: true)
        panel.invalidateShadow()
    }
}

@MainActor
private final class ShelfPanel: NSPanel {
    enum Role {
        case edgeTab
        case shelf

        var takesInput: Bool { self == .shelf }

        /// Keep the expanded panel strictly above the edge tab and standard floating palettes,
        /// while staying below modal panels, status menus, tooltips, and Spotlight.
        var windowLevel: NSWindow.Level {
            switch self {
            case .edgeTab: .floating
            case .shelf: NSWindow.Level(rawValue: NSWindow.Level.floating.rawValue + 1)
            }
        }
    }

    private let takesInput: Bool
    var onEscape: (() -> Void)?

    init(role: Role) {
        self.takesInput = role.takesInput
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        backgroundColor = .clear
        isOpaque = false
        hasShadow = role.takesInput
        isReleasedWhenClosed = false
        isMovable = false
        level = role.windowLevel
        hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        becomesKeyOnlyIfNeeded = true
        ignoresMouseEvents = !role.takesInput
        if role.takesInput { setAccessibilityLabel("代理监控") }
    }

    override var canBecomeKey: Bool { takesInput }
    override var canBecomeMain: Bool { false }
    override func cancelOperation(_ sender: Any?) { onEscape?() }
}

private final class ShelfHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}
