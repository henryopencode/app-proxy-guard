import AppKit
import Foundation

@MainActor
final class AntigravityLauncher: NSObject, NSApplicationDelegate {
    private var forwarding = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        // A URL or file open may arrive just after didFinishLaunching.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) { [weak self] in
            self?.forward()
        }
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        let callbacks = urls.filter { $0.scheme?.lowercased() == "antigravity" }
        let files = urls.filter(\.isFileURL)
        forward(callbacks: callbacks, files: files)
    }

    private func forward(callbacks: [URL] = [], files: [URL] = []) {
        guard !forwarding else { return }
        forwarding = true
        var request = URLComponents()
        request.scheme = "antigravity-protected"
        request.host = "launch"
        var queryItems: [URLQueryItem] = []
        for callback in callbacks {
            queryItems.append(URLQueryItem(name: "callback", value: callback.absoluteString))
        }
        for file in files {
            queryItems.append(URLQueryItem(name: "file", value: file.path))
        }
        if !queryItems.isEmpty {
            request.queryItems = queryItems
        }
        guard let url = request.url else { return }
        let monitor = URL(fileURLWithPath: "/Applications/代理监控.app", isDirectory: true)
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = true
        NSWorkspace.shared.open([url], withApplicationAt: monitor, configuration: configuration) { _, error in
            Task { @MainActor in
                if error != nil {
                    NSApp.activate(ignoringOtherApps: true)
                    let alert = NSAlert()
                    alert.messageText = "无法打开代理监控"
                    alert.informativeText = "请确认「代理监控」仍在「应用程序」里。Antigravity 尚未启动。"
                    alert.runModal()
                }
                NSApp.terminate(nil)
            }
        }
    }
}

@main
enum LauncherProgram {
    @MainActor
    static func main() {
        let app = NSApplication.shared
        let delegate = AntigravityLauncher()
        app.setActivationPolicy(.accessory)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}
