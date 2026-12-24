// Brings a window of the menu-bar launcher forward using AppKit's standard activation and key window path.
import AppKit

@MainActor
extension NSWindowController {
    /// Activates the accessory app and brings this window forward, sized to its content, so it is visible and usable.
    func presentInFront() {
        fitToContent()
        NSApp.activate(ignoringOtherApps: true)
        showWindow(nil)
        window?.makeKeyAndOrderFront(nil)
    }

    /// Makes the window exactly as large as its content needs, keeping its top left corner in place.
    func fitToContent() {
        guard let window, let content = window.contentView else { return }
        content.layoutSubtreeIfNeeded()
        var frame = window.frameRect(forContentRect: NSRect(origin: .zero, size: content.fittingSize))
        frame.origin = NSPoint(x: window.frame.minX, y: window.frame.maxY - frame.height)
        window.setFrame(frame, display: true)
    }
}
