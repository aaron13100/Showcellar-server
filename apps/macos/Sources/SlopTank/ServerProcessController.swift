// Starts and retains one exact bundled child, the server or the optional first-run setup program, until its exit and log cleanup complete.
import Darwin
import Foundation

struct ServerChild {
    enum Role { case setup, server }

    let attemptID: UUID
    let role: Role
    let process: Process
    let logHandle: FileHandle
    let logPath: URL
    /// Length of the log when this child started; everything after it was written by this run.
    let logStart: UInt64
    let executable: URL

    var isRunning: Bool { process.isRunning }
}

@MainActor
final class ServerProcessController {
    private(set) var child: ServerChild?
    private var setupReport: Process?
    private let resources = Bundle.main.resourceURL ?? Bundle.main.bundleURL.appendingPathComponent("Contents/Resources")

    /// The optional first-run setup program. The public build has none. The contract is in apps/macos/README.md.
    var setupProgram: URL? {
        let program = resources.appendingPathComponent("FirstRunSetup/setup")
        return FileManager.default.fileExists(atPath: program.path) ? program : nil
    }

    /// Runs `setup before` as the tracked child, so Stop and Quit end it like the server.
    func launchSetup(_ program: URL, paths: LauncherPaths, attemptID: UUID, onTermination: @escaping (UUID, Int32) -> Void) throws -> ServerChild {
        try requireExecutable(program, name: "setup program")
        return try launch(program, role: .setup, arguments: setupArguments("before", paths: paths), environment: childEnvironment(paths: paths), paths: paths, attemptID: attemptID, onTermination: onTermination)
    }

    /// Runs `setup after` beside the ready server, ending an earlier one. Nobody asked for this run, so a failure is only logged.
    func runSetupReport(_ program: URL, paths: LauncherPaths) {
        setupReport?.terminate()
        let process = Process()
        process.executableURL = program
        process.arguments = setupArguments("after", paths: paths)
        process.environment = childEnvironment(paths: paths)
        process.terminationHandler = { ended in
            if ended.terminationStatus != 0 { NSLog("Showcellar setup program ended with status %d after startup", ended.terminationStatus) }
        }
        do {
            let handle = try openLog(paths.serverLog).handle
            process.standardOutput = handle
            process.standardError = handle
            try process.run()
            setupReport = process
        } catch {
            NSLog("Showcellar setup program did not start: %@", LauncherProblem(error).text)
        }
    }

    func launchServer(paths: LauncherPaths, attemptID: UUID, onTermination: @escaping (UUID, Int32) -> Void) throws -> ServerChild {
        let runtime = resources.appendingPathComponent("Runtimes", isDirectory: true)
            .appendingPathComponent(try currentMacOSRuntimeID(), isDirectory: true)
        let server = runtime.appendingPathComponent("Server/jellyfin")
        let web = resources.appendingPathComponent("Web", isDirectory: true)
        let ffmpeg = resources.appendingPathComponent("ffmpeg/ffmpeg")
        let ffprobe = resources.appendingPathComponent("ffmpeg/ffprobe")
        let preparation = runtime.appendingPathComponent("Preparation", isDirectory: true)
        let preparationWorker = preparation.appendingPathComponent("sloptank-prepare")
        let hasPreparation = FileManager.default.fileExists(atPath: preparation.path)
        let introSkipper = resources.appendingPathComponent("IntroSkipper", isDirectory: true)
        try requireDirectory(server.deletingLastPathComponent(), name: "server resource folder")
        try requireDirectory(web, name: "web client folder")
        try requireDirectory(ffmpeg.deletingLastPathComponent(), name: "FFmpeg resource folder")
        try requireExecutable(server, name: "server")
        try requireRegularFile(web.appendingPathComponent("index.html"), name: "web client index")
        try requireExecutable(ffmpeg, name: "ffmpeg")
        try requireExecutable(ffprobe, name: "ffprobe")
        if hasPreparation {
            try requireDirectory(preparation, name: "media preparation folder")
            try requireExecutable(preparationWorker, name: "media preparation worker")
        }
        try requireRegularFile(introSkipper.appendingPathComponent("meta.json"), name: "intro analysis plugin manifest")
        try requireRegularFile(introSkipper.appendingPathComponent("IntroSkipper.dll"), name: "intro analysis plugin")
        let arguments = [
            "--datadir", paths.data.path,
            "--configdir", paths.config.path,
            "--cachedir", paths.cache.path,
            "--logdir", paths.logs.path,
            "--webdir", web.path,
            "--ffmpeg", ffmpeg.path
        ]
        var environment = childEnvironment(paths: paths)
        environment["PATH"] = ffmpeg.deletingLastPathComponent().path + ":" + (environment["PATH"] ?? "/usr/bin:/bin:/usr/sbin:/sbin")
        environment["JELLYFIN_Permalinks__AuthorityRoot"] = paths.authority.path
        if hasPreparation {
            environment["JELLYFIN_PlaybackPreparation__WorkerPath"] = preparationWorker.path
        }
        environment["JELLYFIN_BundledIntroSkipper__Path"] = introSkipper.path
        return try launch(server, role: .server, arguments: arguments, environment: environment, paths: paths, attemptID: attemptID, onTermination: onTermination)
    }

    /// What this child wrote, for a failure message. After a fatal error that is the reason alone: the stack trace below it stays in the log.
    func output(of child: ServerChild) -> String {
        let limit = 4000
        let written: String
        do {
            let handle = try FileHandle(forReadingFrom: child.logPath)
            defer { handle.closeFile() }
            try handle.seek(toOffset: child.logStart)
            written = String(decoding: try handle.readToEnd() ?? Data(), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        } catch {
            return "(its output in \(child.logPath.path) could not be read: \(error.localizedDescription))"
        }
        if let fatal = written.range(of: "[FTL]", options: .backwards) {
            let reason = written[written.lineRange(for: fatal).lowerBound...].split(separator: "\n").prefix { !$0.hasPrefix("   at ") }
            return String(reason.joined(separator: "\n").prefix(limit))
        }
        return written.isEmpty ? "(nothing)" : String(written.suffix(limit))
    }

    private func setupArguments(_ moment: String, paths: LauncherPaths) -> [String] {
        [moment, "--data", paths.data.path, "--config", paths.config.path, "--cache", paths.cache.path]
    }

    private func childEnvironment(paths: LauncherPaths) -> [String: String] {
        var environment = ProcessInfo.processInfo.environment.filter {
            !$0.key.hasPrefix("JELLYFIN_") && !$0.key.hasPrefix("SLOPTANK_")
        }
        environment["TMPDIR"] = paths.cache.path
        // Only programs started by this launcher should stop when it is gone.
        environment["SLOPTANK_EXIT_WITH_PARENT"] = "1"
        return environment
    }

    private func launch(_ executable: URL, role: ServerChild.Role, arguments: [String], environment: [String: String], paths: LauncherPaths, attemptID: UUID, onTermination: @escaping (UUID, Int32) -> Void) throws -> ServerChild {
        guard child == nil else { throw LauncherFailure.childAlreadyTracked(pid: child?.process.processIdentifier ?? -1) }
        let (handle, logStart) = try openLog(paths.serverLog)
        let process = Process()
        process.executableURL = executable
        process.arguments = arguments
        process.environment = environment
        process.standardOutput = handle
        process.standardError = handle
        process.terminationHandler = { terminatedProcess in
            onTermination(attemptID, terminatedProcess.terminationStatus)
        }
        let ownedChild = ServerChild(attemptID: attemptID, role: role, process: process, logHandle: handle, logPath: paths.serverLog, logStart: logStart, executable: executable)
        child = ownedChild
        do {
            try process.run()
        } catch {
            child = nil
            do {
                try handle.close()
            } catch let closeFailure {
                throw LauncherFailure.operationCleanup(code: "server_launch_log_cleanup_failed", path: paths.serverLog, primary: error, cleanup: closeFailure)
            }
            throw LauncherFailure.processLaunch(path: executable, cause: error)
        }
        return ownedChild
    }

    func isRunning(attemptID: UUID) -> Bool {
        child?.attemptID == attemptID && child?.isRunning == true
    }

    func stop(attemptID: UUID) {
        guard let child, child.attemptID == attemptID, child.isRunning else { return }
        child.process.terminate()
    }

    func finish(attemptID: UUID) throws -> Int32 {
        guard let child, child.attemptID == attemptID else {
            throw LauncherFailure.childOwnershipMismatch(expected: attemptID, actual: self.child?.attemptID)
        }
        guard !child.isRunning else {
            throw LauncherFailure.childAlreadyTracked(pid: child.process.processIdentifier)
        }
        do {
            try child.logHandle.close()
            self.child = nil
            return child.process.terminationStatus
        } catch {
            guard !child.isRunning, self.child?.attemptID == attemptID else {
                throw LauncherFailure.logClose(path: child.logPath, cause: error)
            }
            self.child = nil
            throw LauncherFailure.logClose(path: child.logPath, cause: error)
        }
    }

    /// Opens the log for appending, so the server and the setup program can write to it at the same time.
    private func openLog(_ url: URL) throws -> (handle: FileHandle, end: UInt64) {
        do {
            let descriptor = open(url.path, O_WRONLY | O_APPEND | O_CREAT | O_CLOEXEC, S_IRUSR | S_IWUSR)
            guard descriptor >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
            let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
            return (handle, try handle.seekToEnd())
        } catch {
            throw LauncherFailure.storage(code: "server_log_open_failed", action: "open the server log", path: url, cause: error)
        }
    }

    private func requireExecutable(_ url: URL, name: String) throws {
        var info = stat()
        guard lstat(url.path, &info) == 0 else {
            let failureCode = errno
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The path could not be inspected.", cause: POSIXError(POSIXErrorCode(rawValue: failureCode) ?? .EIO))
        }
        guard info.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG), info.st_mode & mode_t(0o111) != 0 else {
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The resource must be a regular executable file.", cause: nil)
        }
    }

    private func requireRegularFile(_ url: URL, name: String) throws {
        var info = stat()
        guard lstat(url.path, &info) == 0 else {
            let failureCode = errno
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The path could not be inspected.", cause: POSIXError(POSIXErrorCode(rawValue: failureCode) ?? .EIO))
        }
        guard info.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG) else {
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The resource must be a regular file.", cause: nil)
        }
    }

    private func requireDirectory(_ url: URL, name: String) throws {
        var info = stat()
        guard lstat(url.path, &info) == 0 else {
            let failureCode = errno
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The path could not be inspected.", cause: POSIXError(POSIXErrorCode(rawValue: failureCode) ?? .EIO))
        }
        guard info.st_mode & mode_t(S_IFMT) == mode_t(S_IFDIR) else {
            throw LauncherFailure.missingResource(name: name, path: url, detail: "The resource must be a regular directory, not a symbolic link.", cause: nil)
        }
    }
}
