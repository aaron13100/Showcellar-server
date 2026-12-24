// Presents startup progress, shutdown state, and recoverable typed failures.
import AppKit

@MainActor
final class LauncherStatusWindowController: NSWindowController {
    private let coordinator: LauncherCoordinator
    private let titleLabel = NSTextField(labelWithString: "Starting Showcellar")
    private let messageLabel = NSTextField(wrappingLabelWithString: "")
    private let detailLabel = NSTextField(labelWithString: "Technical details")
    private let detailView = NSTextView()
    private let detailScroll = NSScrollView()
    private let spinner = NSProgressIndicator()
    private let retryButton = NSButton(title: "Retry Start", target: nil, action: nil)
    private let openLibraryButton = NSButton(title: "Open Library", target: nil, action: nil)
    private let logButton = NSButton(title: "Open Server Log", target: nil, action: nil)
    private let contents = NSStackView()
    private let buttons = NSStackView()
    private let contentWidth: CGFloat = 452
    private let margin: CGFloat = 24
    private lazy var detailHeight = detailScroll.heightAnchor.constraint(equalToConstant: 120)

    init(coordinator: LauncherCoordinator) {
        self.coordinator = coordinator
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 500, height: 330),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        window.title = "Showcellar"
        window.center()
        super.init(window: window)
        configureContents()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { nil }

    func update(_ state: LauncherState) {
        switch state {
        case .starting:
            showProgress("Starting Showcellar", "This window closes when your library is ready. The first start, and the first one after an update, can take several minutes.")
        case .stopping:
            showProgress("Stopping Showcellar", "Showcellar is finishing safely. This window closes when it is done.")
        case .failed(let problem):
            show(problem, canOpenLibrary: false)
        case .running, .stopped:
            spinner.stopAnimation(nil)
            window?.orderOut(nil)
        }
    }

    func showFinishingStartupStep() {
        showProgress("Stopping Showcellar", "Showcellar is finishing an upgrade or setup step before it stops. This can take several minutes, so leave your Mac on. This window closes when Showcellar has stopped, and anything left is done the next time you open it.")
    }

    func showIssue(_ error: Error, canOpenLibrary: Bool) {
        show(LauncherProblem(error), canOpenLibrary: canOpenLibrary)
    }

    func clearIssue() { window?.orderOut(nil) }

    private func showProgress(_ title: String, _ message: String) {
        titleLabel.stringValue = title
        messageLabel.stringValue = message
        spinner.isHidden = false
        spinner.startAnimation(nil)
        [detailLabel, detailScroll, buttons].forEach { $0.isHidden = true }
        presentInFront()
    }

    private func show(_ problem: LauncherProblem, canOpenLibrary: Bool) {
        titleLabel.stringValue = "Showcellar needs attention"
        messageLabel.stringValue = "\(problem.summary)\n\n\(problem.nextStep)"
        detailView.string = problem.details
        detailView.scrollToBeginningOfDocument(nil)
        spinner.stopAnimation(nil)
        spinner.isHidden = true
        retryButton.title = coordinator.hasOwnedChild ? "Retry Stop" : "Retry Start"
        retryButton.isHidden = canOpenLibrary || !problem.canRetryLaunch
        openLibraryButton.isHidden = !canOpenLibrary
        [detailLabel, detailScroll, buttons].forEach { $0.isHidden = false }
        fitDetails()
        presentInFront()
    }

    /// As tall as the text up to a limit, after which it scrolls.
    private func fitDetails() {
        guard let layout = detailView.layoutManager, let container = detailView.textContainer else { return }
        window?.contentView?.layoutSubtreeIfNeeded()
        layout.ensureLayout(for: container)
        let border = detailScroll.frame.height - detailScroll.contentSize.height
        detailHeight.constant = min(120, layout.usedRect(for: container).height + 2 * detailView.textContainerInset.height + border)
    }

    private func configureContents() {
        guard let content = window?.contentView else { return }
        titleLabel.font = .boldSystemFont(ofSize: 20)
        messageLabel.preferredMaxLayoutWidth = contentWidth
        detailLabel.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        detailLabel.textColor = .secondaryLabelColor
        detailView.isEditable = false
        detailView.isSelectable = true
        detailView.drawsBackground = false
        detailView.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        detailView.textColor = .labelColor
        detailView.isVerticallyResizable = true
        detailView.isHorizontallyResizable = false
        detailView.autoresizingMask = [.width]
        detailView.minSize = NSSize(width: 0, height: 0)
        detailView.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)
        detailView.textContainerInset = NSSize(width: 4, height: 6)
        detailScroll.hasVerticalScroller = true
        detailScroll.borderType = .bezelBorder
        detailScroll.documentView = detailView
        detailView.textContainer?.widthTracksTextView = true
        detailView.textContainer?.containerSize = NSSize(width: detailScroll.contentSize.width, height: CGFloat.greatestFiniteMagnitude)
        spinner.style = .spinning
        spinner.controlSize = .small
        retryButton.target = self
        retryButton.action = #selector(retry)
        retryButton.keyEquivalent = "\r"
        openLibraryButton.target = self
        openLibraryButton.action = #selector(openLibrary)
        openLibraryButton.keyEquivalent = "\r"
        logButton.target = self
        logButton.action = #selector(openLog)
        window?.setAccessibilityIdentifier("sloptank.status.window")
        titleLabel.setAccessibilityIdentifier("sloptank.status.title")
        messageLabel.setAccessibilityIdentifier("sloptank.status.message")
        detailView.setAccessibilityIdentifier("sloptank.status.details")
        detailView.setAccessibilityLabel("Details")
        spinner.setAccessibilityIdentifier("sloptank.status.progress")
        spinner.setAccessibilityLabel("Working")
        retryButton.setAccessibilityIdentifier("sloptank.status.retry")
        openLibraryButton.setAccessibilityIdentifier("sloptank.status.open-library")
        logButton.setAccessibilityIdentifier("sloptank.status.open-log")

        let heading = NSStackView(views: [spinner, titleLabel])
        heading.spacing = 10
        buttons.addView(logButton, in: .leading)
        buttons.addView(retryButton, in: .trailing)
        buttons.addView(openLibraryButton, in: .trailing)
        contents.orientation = .vertical
        contents.alignment = .leading
        contents.spacing = 12
        [heading, messageLabel, detailLabel, detailScroll, buttons].forEach { contents.addArrangedSubview($0) }
        contents.setCustomSpacing(18, after: messageLabel)
        contents.setCustomSpacing(6, after: detailLabel)
        contents.setCustomSpacing(18, after: detailScroll)
        contents.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(contents)
        NSLayoutConstraint.activate([
            contents.widthAnchor.constraint(equalToConstant: contentWidth),
            contents.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: margin),
            contents.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -margin),
            contents.topAnchor.constraint(equalTo: content.topAnchor, constant: margin),
            contents.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -margin),
            messageLabel.widthAnchor.constraint(equalToConstant: contentWidth),
            detailScroll.widthAnchor.constraint(equalToConstant: contentWidth),
            detailHeight,
            buttons.widthAnchor.constraint(equalToConstant: contentWidth)
        ])
    }

    @objc private func retry() { coordinator.retry() }
    @objc private func openLibrary() { coordinator.openLibrary() }
    @objc private func openLog() { coordinator.revealLog() }
}
