// Typed launch and storage failures retain their original cause and useful location.
import Foundation

/// What the status window says about a failure: plain words first, the exact code and technical text apart from them.
struct LauncherProblem: Equatable {
    let summary: String
    let nextStep: String
    let details: String
    let canRetryLaunch: Bool

    /// Everything in one piece, for an alert or a log line.
    var text: String { "\(summary)\n\n\(nextStep)\n\n\(details)" }

    /// Untyped errors keep their own description.
    init(_ error: Error) {
        let typed = error as? LauncherFailure
        summary = typed?.plainSummary ?? "Showcellar ran into an unexpected problem."
        nextStep = typed?.recoverySuggestion ?? "Choose Retry Start. If this keeps happening, choose Open Server Log and share the log with whoever is helping you."
        details = "\(error.localizedDescription)\n\nError code: \(typed?.code ?? "unexpected_error")"
        canRetryLaunch = typed?.canRetryLaunch ?? true
    }
}

enum LauncherFailure: LocalizedError, CustomNSError {
    case missingResource(name: String, path: URL, detail: String, cause: Error?)
    case storage(code: String, action: String, path: URL, cause: Error)
    case dataLocation(code: String, path: URL, detail: String, cause: Error?)
    case profileConfiguration(code: String, path: URL, detail: String, cause: Error?)
    case alreadyRunning(lockPath: URL)
    case processLaunch(path: URL, cause: Error)
    case operationCleanup(code: String, path: URL, primary: Error, cleanup: Error)
    case childAlreadyTracked(pid: Int32)
    case childOwnershipMismatch(expected: UUID, actual: UUID?)
    /// `output` is what the server last reported, given only when it exits before it was ready.
    case processExited(path: URL, status: Int32, output: String?)
    case setupFailed(path: URL, status: Int32, output: String)
    case readinessTimedOut(url: URL, attempts: Int, lastFailure: Error?)
    case readinessRequest(url: URL, path: URL?, status: Int?, detail: String, cause: Error?)
    case serverIdentityMismatch(expected: String, received: String, path: URL)
    case invalidNetworkConfiguration(path: URL, detail: String, cause: Error?)
    case gracefulStopTimedOut(pid: Int32, seconds: Int, priorFailure: Error?)
    case stopTimerFailed(path: URL, cause: Error)
    case logClose(path: URL, cause: Error)
    case browserOpen(url: URL)

    var code: String {
        switch self {
        case .missingResource: return "resource_missing"
        case .storage(let code, _, _, _): return code
        case .dataLocation(let code, _, _, _): return code
        case .profileConfiguration(let code, _, _, _): return code
        case .alreadyRunning: return "launcher_already_running"
        case .processLaunch: return "server_process_launch_failed"
        case .operationCleanup(let code, _, _, _): return code
        case .childAlreadyTracked: return "server_child_already_tracked"
        case .childOwnershipMismatch: return "server_child_ownership_mismatch"
        case .processExited: return "server_process_exited"
        case .setupFailed: return "first_run_setup_failed"
        case .readinessTimedOut: return "server_readiness_timeout"
        case .readinessRequest: return "server_readiness_request_failed"
        case .serverIdentityMismatch: return "server_identity_mismatch"
        case .invalidNetworkConfiguration: return "network_configuration_invalid"
        case .gracefulStopTimedOut: return "server_stop_timeout"
        case .stopTimerFailed: return "server_stop_timer_failed"
        case .logClose: return "server_log_close_failed"
        case .browserOpen: return "browser_open_failed"
        }
    }

    var underlyingCause: Error? {
        switch self {
        case .storage(_, _, _, let cause), .processLaunch(_, let cause), .logClose(_, let cause), .stopTimerFailed(_, let cause): return cause
        case .missingResource(_, _, _, let cause): return cause
        case .operationCleanup(_, _, let primary, _): return primary
        case .dataLocation(_, _, _, let cause), .profileConfiguration(_, _, _, let cause), .readinessTimedOut(_, _, let cause): return cause
        case .gracefulStopTimedOut(_, _, let cause): return cause
        case .readinessRequest(_, _, _, _, let cause), .invalidNetworkConfiguration(_, _, let cause): return cause
        default: return nil
        }
    }

    var errorDescription: String? {
        switch self {
        case let .missingResource(name, path, detail, cause): return "The bundled \(name) at \(path.path) is unavailable: \(detail)\(cause.map { " Cause: \($0.localizedDescription)" } ?? "")"
        case let .storage(_, action, path, cause): return "Could not \(action) at \(path.path): \(cause.localizedDescription)"
        case let .dataLocation(_, path, detail, cause):
            return "The selected server data location at \(path.path) is unavailable: \(detail)\(cause.map { " (\($0.localizedDescription))" } ?? "")"
        case let .profileConfiguration(_, path, detail, cause):
            return "The private Showcellar profile configuration at \(path.path) is unavailable: \(detail)\(cause.map { " Cause: \($0.localizedDescription)" } ?? "")"
        case let .alreadyRunning(path): return "Another Showcellar launcher holds the instance lock at \(path.path)."
        case let .processLaunch(path, cause): return "Could not start the bundled program at \(path.path): \(cause.localizedDescription)"
        case let .operationCleanup(_, path, primary, cleanup): return "Operation failed at \(path.path): \(primary.localizedDescription). Cleanup also failed: \(cleanup.localizedDescription)."
        case let .childAlreadyTracked(pid): return "Showcellar still tracks server process \(pid); it will not start a second child."
        case let .childOwnershipMismatch(expected, actual): return "The server child attempt changed unexpectedly (expected \(expected.uuidString), found \(actual?.uuidString ?? "no tracked child")). Showcellar will not signal another process."
        case let .processExited(path, status, output):
            let exit = "The bundled server at \(path.path) exited with status \(status)."
            return output.map { "The server reported:\n\n\($0)\n\n\(exit)" } ?? exit
        case let .setupFailed(path, status, output):
            return "The setup program reported:\n\n\(output)\n\nThe program at \(path.path) ended with status \(status)."
        case let .readinessTimedOut(url, attempts, failure):
            return "The server did not become ready at \(url.absoluteString) after \(attempts) checks. Last error: \(failure?.localizedDescription ?? "none")."
        case let .readinessRequest(url, path, status, detail, cause):
            let response = status.map { "HTTP \($0)" } ?? "no HTTP response"
            let file = path.map { " Identity file: \($0.path)." } ?? ""
            return "Could not verify \(url.absoluteString) (\(response)): \(detail).\(file)\(cause.map { " Cause: \($0.localizedDescription)." } ?? "")"
        case let .serverIdentityMismatch(expected, received, path):
            return "A server at \(path.path) answered with identity \(received); this installation expects \(expected). It was not opened."
        case let .invalidNetworkConfiguration(path, detail, cause):
            return "Invalid network configuration at \(path.path): \(detail)\(cause.map { " Cause: \($0.localizedDescription)" } ?? "")"
        case let .gracefulStopTimedOut(pid, seconds, prior): return "Server process \(pid) did not stop within \(seconds) seconds. It remains tracked by Showcellar.\(prior.map { " The preceding failure was: \($0.localizedDescription)" } ?? "")"
        case let .stopTimerFailed(path, cause): return "Could not track the graceful stop deadline for \(path.path): \(cause.localizedDescription). The child remains tracked."
        case let .logClose(path, cause): return "Could not close the server log at \(path.path): \(cause.localizedDescription)"
        case let .browserOpen(url): return "macOS declined to open the library at \(url.absoluteString) in the default browser."
        }
    }

    /// One plain sentence saying what went wrong, for someone who has never seen a server log.
    var plainSummary: String {
        switch self {
        case .missingResource: return "This copy of Showcellar is incomplete."
        case .storage, .dataLocation: return "Showcellar cannot use the folder where it keeps its data."
        case .profileConfiguration: return "Showcellar cannot read its saved settings for this library."
        case .alreadyRunning: return "Showcellar is already running."
        case .processLaunch: return "A part of Showcellar could not start."
        case .processExited(_, _, let output): return output == nil ? "Showcellar's server stopped unexpectedly." : "Showcellar's server could not start."
        case .setupFailed: return "Showcellar could not finish setting up."
        case .readinessTimedOut, .readinessRequest: return "Showcellar's server started but is not answering yet."
        case .serverIdentityMismatch: return "Another program is already using the address Showcellar needs."
        case .invalidNetworkConfiguration: return "Showcellar's saved network settings cannot be used."
        case .gracefulStopTimedOut: return "Showcellar's server is taking a long time to stop."
        case .browserOpen: return "Showcellar is running, but your Mac would not open the web browser."
        case .operationCleanup, .childAlreadyTracked, .childOwnershipMismatch, .logClose, .stopTimerFailed:
            return "Showcellar ran into a problem while starting or stopping its server."
        }
    }

    /// What a person can do next, using only the menu bar icon and this window.
    var recoverySuggestion: String? {
        switch self {
        case .missingResource: return "Download Showcellar again and replace the app in your Applications folder."
        case .alreadyRunning: return "Click the Showcellar icon in the menu bar at the top of the screen and choose Open Library."
        case .serverIdentityMismatch: return "Quit the other media server (for example Jellyfin), then choose Retry Start. Showcellar did not open the other server."
        case .invalidNetworkConfiguration: return "Choose Retry Start. If this keeps happening, choose Open Server Log and share the log with whoever is helping you; Showcellar never changes these settings on its own."
        case .gracefulStopTimedOut: return "Choose Retry Stop. Showcellar keeps tracking its server and will not start a second one."
        case .operationCleanup, .childAlreadyTracked, .childOwnershipMismatch, .logClose, .stopTimerFailed: return "Choose Retry Start or Retry Stop. If this keeps happening, choose Open Server Log and share the log with whoever is helping you."
        case .browserOpen: return "Set a default web browser in macOS settings, then choose Open Library."
        case .dataLocation: return "Choose an empty folder or a folder that already holds a Showcellar library. Nothing was moved."
        case .profileConfiguration: return "Reconnect the drive or folder that holds your library and choose Retry Start. Showcellar will not create a second library on its own."
        default: return "Choose Retry Start. If this keeps happening, choose Open Server Log and share the log with whoever is helping you."
        }
    }

    var failureReason: String? { code }
    var canRetryLaunch: Bool {
        if case .alreadyRunning = self { return false }
        return true
    }

    var errorUserInfo: [String: Any] {
        var info: [String: Any] = [
            NSLocalizedDescriptionKey: errorDescription ?? code,
            NSLocalizedFailureReasonErrorKey: code,
            "SlopTankFailureCode": code
        ]
        if let underlyingCause { info[NSUnderlyingErrorKey] = underlyingCause }
        if case let .operationCleanup(_, _, _, cleanup) = self { info["SlopTankCleanupError"] = cleanup }
        return info
    }

    static var errorDomain: String { "org.sloptank.desktop.launcher" }

    var errorCode: Int {
        switch self {
        case .missingResource: return 1001
        case .storage: return 1002
        case .dataLocation: return 1003
        case .profileConfiguration: return 1018
        case .alreadyRunning: return 1004
        case .processLaunch: return 1005
        case .operationCleanup: return 1006
        case .childAlreadyTracked: return 1007
        case .childOwnershipMismatch: return 1008
        case .processExited: return 1009
        case .readinessTimedOut: return 1010
        case .readinessRequest: return 1011
        case .serverIdentityMismatch: return 1012
        case .invalidNetworkConfiguration: return 1013
        case .gracefulStopTimedOut: return 1014
        case .stopTimerFailed: return 1015
        case .logClose: return 1016
        case .browserOpen: return 1017
        case .setupFailed: return 1020
        }
    }
}
