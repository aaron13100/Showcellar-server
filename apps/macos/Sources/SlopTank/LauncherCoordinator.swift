// Owns launcher state transitions, exact child attempts, readiness, and graceful shutdown.
import AppKit
import Foundation

@MainActor
final class LauncherCoordinator {
    private let storage: LauncherStorage
    private let processController = ServerProcessController()
    private let readiness = ServerReadinessClient()
    private var paths: LauncherPaths?
    private var instanceLease: SingleInstanceLease?
    private var activeAttempt: UUID?
    private var readinessTask: Task<Void, Never>?
    private var openLibraryTask: Task<Void, Never>?
    private var stopTimeoutTask: Task<Void, Never>?
    private var failureAfterStop: Error?
    private var terminationRequested = false
    private let gracefulStopSeconds = 60

    private(set) var state: LauncherState = .stopped {
        didSet { onStateChange?(state) }
    }
    var onStateChange: ((LauncherState) -> Void)?
    var onIssue: ((Error, Bool) -> Void)?
    var onIssueCleared: (() -> Void)?
    var onDataLocationChange: (() -> Void)?
    var onStartRequested: (() -> Void)?
    var onSetupCancelled: (() -> Void)?
    /// A stop is waiting for a server that is still starting, which ends only between two of its steps.
    var onFinishingStartupStep: (() -> Void)?
    var onStoppedForQuit: (() -> Void)?

    init(storage: LauncherStorage) { self.storage = storage }

    var hasOwnedChild: Bool { processController.child != nil }
    var hasRunningChild: Bool { processController.child?.isRunning == true }
    var canOpenLibrary: Bool { state == .running && hasRunningChild }
    var canStop: Bool { hasOwnedChild }
    var canChangeDataRoot: Bool { activeAttempt == nil && !hasOwnedChild && (state == .stopped || isFailed) && storage.canChooseDataRoot }
    var dataRootDisplayPath: String { storage.dataRootDisplayPath }

    func start() {
        guard activeAttempt == nil, !hasOwnedChild, state == .stopped || isFailed else { return }
        readinessTask?.cancel()
        openLibraryTask?.cancel()
        failureAfterStop = nil
        terminationRequested = false
        onStartRequested?()
        state = .starting
        failIfThrown {
            try acquireInstanceLease()
            let paths = try storage.preparePaths()
            self.paths = paths
            // Never ready yet: an optional bundled program may prepare the new library first.
            if storage.needsFirstRunWelcome, let program = processController.setupProgram {
                try launchChild { try processController.launchSetup(program, paths: paths, attemptID: $0, onTermination: $1) }
            } else {
                try startServer(paths: paths)
            }
        }
    }

    private func startServer(paths: LauncherPaths) throws {
        try NetworkSettings.prepareFirstRun(at: paths.networkConfiguration)
        let settings = try NetworkSettings.load(from: paths.networkConfiguration)
        let child = try launchChild { try processController.launchServer(paths: paths, attemptID: $0, onTermination: $1) }
        let attemptID = child.attemptID
        readinessTask = Task { @MainActor [weak self] in
            guard let coordinator = self else { return }
            do {
                try await coordinator.readiness.waitUntilReady(settings: settings, paths: paths, child: child)
                guard !Task.isCancelled, coordinator.activeAttempt == attemptID, coordinator.processController.isRunning(attemptID: attemptID) else { return }
                coordinator.state = .running
                try coordinator.storage.markStartupCompleted()
                coordinator.onDataLocationChange?()
                if NSWorkspace.shared.open(settings.libraryURL) {
                    coordinator.onIssueCleared?()
                } else {
                    coordinator.onIssue?(LauncherFailure.browserOpen(url: settings.libraryURL), true)
                }
                if let program = coordinator.processController.setupProgram {
                    coordinator.processController.runSetupReport(program, paths: paths)
                }
            } catch is CancellationError {
                return
            } catch {
                guard coordinator.activeAttempt == attemptID, !Task.isCancelled else { return }
                coordinator.failAndStop(error, attemptID: attemptID)
            }
        }
    }

    /// Gives a new child its attempt identity and routes its exit to `childTerminated`.
    @discardableResult
    private func launchChild(_ launch: (UUID, @escaping (UUID, Int32) -> Void) throws -> ServerChild) throws -> ServerChild {
        let attemptID = UUID()
        activeAttempt = attemptID
        return try launch(attemptID) { [weak coordinator = self] id, status in
            Task { @MainActor [weak coordinator] in coordinator?.childTerminated(attemptID: id, status: status) }
        }
    }

    private func failIfThrown(_ step: () throws -> Void) {
        do { try step() } catch {
            activeAttempt = nil
            fail(error)
        }
    }

    private func fail(_ error: Error) {
        state = .failed(LauncherProblem(error))
    }

    func stop() {
        if activeAttempt == nil, let child = processController.child { activeAttempt = child.attemptID }
        guard let attemptID = activeAttempt else {
            if terminationRequested { onStoppedForQuit?() }
            return
        }
        readinessTask?.cancel()
        readinessTask = nil
        openLibraryTask?.cancel()
        openLibraryTask = nil
        guard let child = processController.child, child.attemptID == attemptID else {
            let failure = LauncherFailure.childOwnershipMismatch(expected: attemptID, actual: processController.child?.attemptID)
            fail(failure)
            return
        }
        if !child.isRunning {
            childTerminated(attemptID: attemptID, status: child.process.terminationStatus)
            return
        }
        let mayBeStarting = state != .running && child.role == .server
        state = .stopping
        processController.stop(attemptID: attemptID)
        armStopTimeout(child: child, mayBeStarting: mayBeStarting)
    }

    /// The address Open Library would open, read from the server's saved network settings.
    func libraryURL() throws -> URL {
        guard let paths else { throw LauncherFailure.processExited(path: URL(fileURLWithPath: dataRootDisplayPath), status: -1, output: nil) }
        return try NetworkSettings.load(from: paths.networkConfiguration).libraryURL
    }

    func openLibrary() {
        guard canOpenLibrary, let attemptID = activeAttempt, let paths, let child = processController.child else {
            onIssue?(LauncherFailure.processExited(path: paths?.profile ?? URL(fileURLWithPath: dataRootDisplayPath), status: -1, output: nil), false)
            return
        }
        openLibraryTask?.cancel()
        openLibraryTask = Task { @MainActor [weak self] in
            guard let coordinator = self else { return }
            do {
                let settings = try NetworkSettings.load(from: paths.networkConfiguration)
                try await coordinator.readiness.verifyReady(settings: settings, paths: paths)
                guard !Task.isCancelled, coordinator.activeAttempt == attemptID, coordinator.processController.isRunning(attemptID: attemptID), child.attemptID == attemptID else { return }
                guard NSWorkspace.shared.open(settings.libraryURL) else {
                    coordinator.onIssue?(LauncherFailure.browserOpen(url: settings.libraryURL), true)
                    return
                }
                coordinator.onIssueCleared?()
            } catch is CancellationError {
                return
            } catch {
                guard !Task.isCancelled, coordinator.activeAttempt == attemptID else { return }
                coordinator.onIssue?(error, true)
            }
        }
    }

    func chooseDataRoot() {
        guard canChangeDataRoot else { return }
        do {
            try acquireInstanceLease()
            try storage.chooseDataRoot()
            onDataLocationChange?()
        } catch {
            onIssue?(error, false)
        }
    }

    func retry() {
        if hasOwnedChild { stop() } else { start() }
    }

    func revealLog() {
        let log = paths?.serverLog ?? URL(fileURLWithPath: dataRootDisplayPath).appendingPathComponent("Logs/server.log")
        NSWorkspace.shared.activateFileViewerSelecting([log])
    }

    /// The app was opened again while it was already running (there is no Dock icon or window to click).
    func handleReopen() -> LauncherReopenAction {
        let action = state.reopenAction(canOpenLibrary: canOpenLibrary, hasOwnedChild: hasOwnedChild)
        switch action {
        case .openLibrary: openLibrary()
        case .start: start()
        case .showStatus: break
        }
        return action
    }

    func requestQuit() {
        terminationRequested = true
        if activeAttempt == nil, let child = processController.child { activeAttempt = child.attemptID }
        if hasOwnedChild { stop() } else { onStoppedForQuit?() }
    }

    private var isFailed: Bool {
        if case .failed = state { return true }
        return false
    }

    private func acquireInstanceLease() throws {
        guard instanceLease == nil else { return }
        let lease = SingleInstanceLease()
        let support = try storage.prepareSupportDirectoryForLock()
        try lease.acquire(at: support.appendingPathComponent("launcher.lock"))
        instanceLease = lease
    }

    private func failAndStop(_ error: Error, attemptID: UUID) {
        guard activeAttempt == attemptID else { return }
        failureAfterStop = error
        stop()
    }

    private func childTerminated(attemptID: UUID, status: Int32) {
        guard activeAttempt == attemptID else { return }
        guard let child = processController.child else { return }
        let wasReady = state == .running
        readinessTask?.cancel()
        readinessTask = nil
        openLibraryTask?.cancel()
        openLibraryTask = nil
        stopTimeoutTask?.cancel()
        stopTimeoutTask = nil
        do {
            _ = try processController.finish(attemptID: attemptID)
        } catch {
            guard !processController.isRunning(attemptID: attemptID) else {
                fail(error)
                return
            }
            activeAttempt = nil
            failureAfterStop = nil
            fail(error)
            return
        }
        activeAttempt = nil
        if terminationRequested {
            state = .stopped
            onStoppedForQuit?()
        } else if let failureAfterStop {
            self.failureAfterStop = nil
            fail(failureAfterStop)
        } else if state == .stopping {
            state = .stopped
        } else if child.role == .setup {
            setupEnded(child, status: status)
        } else {
            fail(LauncherFailure.processExited(path: child.executable, status: status, output: wasReady ? nil : processController.output(of: child)))
        }
    }

    /// The setup program ended by itself. Its exit codes are a contract with whoever bundles it (apps/macos/README.md).
    private func setupEnded(_ child: ServerChild, status: Int32) {
        switch status {
        case 0:
            failIfThrown {
                guard let paths else { throw LauncherFailure.childOwnershipMismatch(expected: child.attemptID, actual: nil) }
                try startServer(paths: paths)
            }
        case 3:
            state = .stopped
            onSetupCancelled?()
        default:
            fail(LauncherFailure.setupFailed(path: child.executable, status: status, output: processController.output(of: child)))
        }
    }

    /// A server whose startup page still answers is alive and finishing a step, such as a library upgrade, that has
    /// no time limit: the stop then waits for it to exit. It is asked at once and again before a failure is reported.
    private func armStopTimeout(child: ServerChild, mayBeStarting: Bool) {
        stopTimeoutTask?.cancel()
        stopTimeoutTask = Task { @MainActor [weak self] in
            do {
                if await self?.waitsForStartupStep(child: child, mayBeStarting: mayBeStarting) == true { return }
                try await LauncherClock.sleep(nanoseconds: UInt64(gracefulStopSeconds) * 1_000_000_000)
                if await self?.waitsForStartupStep(child: child, mayBeStarting: mayBeStarting) == true { return }
            } catch is CancellationError {
                return
            } catch {
                guard let coordinator = self, coordinator.activeAttempt == child.attemptID else { return }
                let failure = LauncherFailure.stopTimerFailed(path: child.executable, cause: error)
                coordinator.failureAfterStop = failure
                coordinator.fail(failure)
                return
            }
            guard let coordinator = self,
                  !Task.isCancelled,
                  coordinator.activeAttempt == child.attemptID,
                  coordinator.processController.isRunning(attemptID: child.attemptID) else { return }
            let failure = LauncherFailure.gracefulStopTimedOut(pid: child.process.processIdentifier, seconds: coordinator.gracefulStopSeconds, priorFailure: coordinator.failureAfterStop)
            coordinator.failureAfterStop = failure
            coordinator.fail(failure)
        }
    }

    private func waitsForStartupStep(child: ServerChild, mayBeStarting: Bool) async -> Bool {
        guard mayBeStarting, let paths else { return false }
        let settings: NetworkSettings
        do {
            settings = try NetworkSettings.load(from: paths.networkConfiguration)
        } catch {
            NSLog("Showcellar could not ask its stopping server what it is doing: %@", LauncherProblem(error).text)
            return false
        }
        guard await readiness.isStillStarting(settings: settings, paths: paths),
              !Task.isCancelled, activeAttempt == child.attemptID, processController.isRunning(attemptID: child.attemptID) else { return false }
        onFinishingStartupStep?()
        return true
    }
}
