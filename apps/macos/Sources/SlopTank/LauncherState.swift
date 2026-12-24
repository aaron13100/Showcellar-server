// The launcher's server state and what a second double-click of the app should do in each state.
import Foundation

enum LauncherState: Equatable {
    case stopped
    case starting
    case running
    case stopping
    case failed(LauncherProblem)
}

/// What the running app does when the user opens it again from Applications or Finder.
enum LauncherReopenAction: Equatable {
    /// The server is ready: open the library in the browser, as if the menu's Open Library was chosen.
    case openLibrary
    /// The server is not running: start it again, as if the menu's Start or Retry was chosen.
    case start
    /// The server is busy or needs attention: bring the status window forward.
    case showStatus
}

extension LauncherState {
    /// Showcellar has no Dock icon or window of its own, so opening it a second time must do something visible.
    func reopenAction(canOpenLibrary: Bool, hasOwnedChild: Bool) -> LauncherReopenAction {
        switch self {
        case .running: return canOpenLibrary ? .openLibrary : .showStatus
        case .stopped: return .start
        case .failed: return hasOwnedChild ? .showStatus : .start
        case .starting, .stopping: return .showStatus
        }
    }
}
