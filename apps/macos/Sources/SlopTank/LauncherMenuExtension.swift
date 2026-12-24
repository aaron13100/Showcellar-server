// Adds the menu items declared by an optional helper app inside Showcellar.app, and runs that app when one is chosen.
import AppKit

/// One entry of `SlopTankMenuItems` in the helper's Info.plist.
struct LauncherExtensionItem {
    let title: String
    let action: String
    let needsServer: Bool
}

@MainActor
final class LauncherMenuExtension: NSObject {
    private(set) var items: [LauncherExtensionItem] = []
    private let executable: URL?
    private let libraryURL: () throws -> URL
    private var running: [String: Process] = [:]

    /// Reads `Contents/Helpers/MenuExtension.app` once. Without it there are no items and nothing runs.
    init(libraryURL: @escaping () throws -> URL) {
        self.libraryURL = libraryURL
        let location = Bundle.main.bundleURL.appendingPathComponent("Contents/Helpers/MenuExtension.app")
        let bundle = Bundle(url: location)
        executable = bundle?.executableURL
        super.init()
        guard let bundle else { return }
        guard executable != nil else {
            NSLog("Showcellar menu extension has no executable: %@", location.path)
            return
        }
        for entry in bundle.object(forInfoDictionaryKey: "SlopTankMenuItems") as? [Any] ?? [] {
            guard let fields = entry as? [String: Any],
                  let title = fields["title"] as? String, !title.isEmpty,
                  let action = fields["action"] as? String, !action.isEmpty else {
                NSLog("Showcellar menu extension item skipped, it needs a title and an action: %@", String(describing: entry))
                continue
            }
            items.append(LauncherExtensionItem(title: title, action: action, needsServer: fields["needsServer"] as? Bool ?? false))
        }
    }

    /// Runs the helper once with no arguments. A failure is only logged: nobody asked for this run.
    func runAtLaunch() {
        guard let executable else { return }
        do { _ = try start(executable, arguments: []) } catch {
            NSLog("Showcellar menu extension did not start: %@", failureText(executable, error))
        }
    }

    func menuItems(needingServer: Bool, enabled: Bool) -> [NSMenuItem] {
        items.filter { $0.needsServer == needingServer }.map { entry in
            let value = NSMenuItem(title: entry.title, action: #selector(choose(_:)), keyEquivalent: "")
            value.target = self
            value.representedObject = entry
            value.isEnabled = enabled
            return value
        }
    }

    @objc private func choose(_ sender: NSMenuItem) {
        guard let executable, let entry = sender.representedObject as? LauncherExtensionItem else { return }
        // Ending this item's earlier run means one item never has two windows.
        running[entry.action]?.terminate()
        var arguments = [entry.action]
        if entry.needsServer {
            do { arguments.append(try libraryURL().absoluteString) } catch {
                present(LauncherProblem(error).text)
                return
            }
        }
        do { running[entry.action] = try start(executable, arguments: arguments) } catch {
            present(failureText(executable, error))
        }
    }

    private func start(_ executable: URL, arguments: [String]) throws -> Process {
        let process = Process()
        process.executableURL = executable
        process.arguments = arguments
        try process.run()
        return process
    }

    private func failureText(_ executable: URL, _ error: Error) -> String {
        let underlying = error as NSError
        return "Could not run \(executable.path): \(error.localizedDescription) (\(underlying.domain) \(underlying.code))"
    }

    private func present(_ text: String) {
        NSLog("Showcellar menu extension item failed: %@", text)
        let alert = NSAlert()
        alert.messageText = "Showcellar could not run that menu item"
        alert.informativeText = text
        alert.addButton(withTitle: "OK")
        NSApp.activate(ignoringOtherApps: true)
        alert.runModal()
    }
}
